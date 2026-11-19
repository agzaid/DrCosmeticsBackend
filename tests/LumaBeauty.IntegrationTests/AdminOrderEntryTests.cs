using System.Net;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.OrderEntry.Commands.PlaceAdminOrder;
using LumaBeauty.Application.UseCases.OrderEntry.Queries.PreviewAdminOrder;
using Microsoft.Extensions.DependencyInjection;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// Orders entered by an administrator for a customer (the handlers behind the "new order" page): server-side pricing,
/// guarded stock, ledger, coupon use, double-submit safety, linking to a customer account.
/// </summary>
public sealed class AdminOrderEntryTests : AdminTestBase
{
    public AdminOrderEntryTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private static ShippingAddressDto Address(string name = "Mona Samir", string mobile = "01112345678") =>
        new(name, mobile, "Cairo", "Nasr City", "12 El-Nasr Street, Apt 4", "Apt 4", "Call first");

    private static string NewSubmissionId() => Guid.NewGuid().ToString("N");

    private async Task<(Result<AdminOrderEntryResult> Result, string AdminId)> PlaceAsync(
        AdminOrderEntry entry, string? adminId = null, string? submissionId = null)
    {
        adminId ??= (await CreateUserAsync($"entry-admin-{Guid.NewGuid():N}@example.com", admin: true)).UserId;
        using var scope = Fixture.Services.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        return (await mediator.Send(
            new PlaceAdminOrderCommand(entry, adminId, submissionId ?? NewSubmissionId()),
            CancellationToken.None), adminId);
    }

    private static AdminOrderEntry Entry(
        string variantId,
        int quantity = 1,
        string? coupon = null,
        bool waive = false,
        string? customerId = null,
        ShippingAddressDto? address = null,
        string? note = null) =>
        new(new[] { new AdminOrderEntryLine(variantId, quantity) }, address ?? Address(), customerId, coupon, waive, note);

    private Task<int> OrderCountAsync(string variantId) =>
        ScalarAsync<int>("SELECT COUNT(*) FROM OrderItems WHERE VariantId = @id", ("@id", variantId));

    [Fact]
    public async Task The_server_prices_the_order_takes_stock_and_leaves_a_ledger_row_per_unit_sold()
    {
        var cheap = await NewVariantAsync(price: 100m, stock: 5);
        var dear = await NewVariantAsync(price: 380m, stock: 10);
        var before = await LedgerHighWaterAsync(dear);

        var (result, adminId) = await PlaceAsync(new AdminOrderEntry(
            new[] { new AdminOrderEntryLine(cheap, 1), new AdminOrderEntryLine(dear, 1) },
            Address(), null, null, false, "Phone order, regular customer"));

        Assert.True(result.IsSuccess, result.Error?.Message);
        var order = result.Value!.Order;
        // 480 is below the free-delivery threshold, so the standard fee applies: 480 + 50.
        Assert.Equal(480m, order.Subtotal);
        Assert.Equal(50m, order.DeliveryFee);
        Assert.Equal(530m, order.Total);
        Assert.Equal("Pending", order.Status);
        Assert.Equal("Unpaid", order.PaymentStatus);
        Assert.False(result.Value.IsReplay);
        Assert.Contains("Phone order, regular customer", order.StatusHistory.Single().Note);

        Assert.Equal("Admin", await ScalarAsync<string>("SELECT Origin FROM Orders WHERE Id = @id", ("@id", order.Id)));
        Assert.Equal(4, await StockOfAsync(cheap));
        Assert.Equal(9, await StockOfAsync(dear));

        var ledger = await LedgerSinceAsync(dear, before);
        var row = Assert.Single(ledger);
        Assert.Equal(-1, row.Delta);
        Assert.Equal(10, row.PreviousStock);
        Assert.Equal(9, row.NewStock);
        Assert.Equal(order.Id, row.OrderId);
        Assert.Equal("Order placed by an administrator", row.Reason);
        Assert.Equal(
            adminId, await ScalarAsync<string>("SELECT TOP 1 ActorId FROM InventoryAdjustments WHERE OrderId = @id", ("@id", order.Id)));
    }

    [Fact]
    public async Task A_waived_delivery_fee_is_left_off_the_total_and_the_preview_agrees_with_the_order()
    {
        var variant = await NewVariantAsync(price: 100m, stock: 5);

        using var scope = Fixture.Services.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var charged = await mediator.Send(
            new PreviewAdminOrderQuery([new AdminOrderEntryLine(variant, 2)], null, WaiveDeliveryFee: false),
            CancellationToken.None);
        var waived = await mediator.Send(
            new PreviewAdminOrderQuery([new AdminOrderEntryLine(variant, 2)], null, WaiveDeliveryFee: true),
            CancellationToken.None);
        Assert.Equal(250m, charged.Value!.Total);
        Assert.Equal(200m, waived.Value!.Total);
        Assert.Equal(0m, waived.Value.DeliveryFee);

        var (placed, _) = await PlaceAsync(Entry(variant, quantity: 2, waive: true));

        Assert.True(placed.IsSuccess, placed.Error?.Message);
        Assert.Equal(0m, placed.Value!.Order.DeliveryFee);
        Assert.Equal(waived.Value.Total, placed.Value.Order.Total);
        Assert.Contains("delivery fee waived", placed.Value.Order.StatusHistory.Single().Note);
    }

    [Fact]
    public async Task A_valid_coupon_is_applied_and_counted_and_a_bad_one_refuses_the_whole_order()
    {
        var admin = await NewAdminAsync();
        var code = await CreateCouponAsync(admin, $"ENT{Guid.NewGuid():N}"[..12].ToUpperInvariant(), usageLimit: 5, percent: 10m);
        var variant = await NewVariantAsync(price: 380m, stock: 10);

        var (good, _) = await PlaceAsync(Entry(variant, coupon: code.ToLowerInvariant()));
        Assert.True(good.IsSuccess, good.Error?.Message);
        Assert.Equal(38m, good.Value!.Order.DiscountAmount);
        Assert.Equal(code, good.Value.Order.DiscountCode);
        Assert.Equal(1, await CouponUsageAsync(code));
        Assert.Equal(1, await ScalarAsync<int>("SELECT COUNT(*) FROM DiscountRedemptions WHERE OrderId = @id", ("@id", good.Value.Order.Id)));

        var stockBefore = await StockOfAsync(variant);
        var (bad, _) = await PlaceAsync(Entry(variant, coupon: "NO-SUCH-COUPON"));
        Assert.False(bad.IsSuccess);
        Assert.True(bad.Error!.Fields!.ContainsKey("discountCode"));
        Assert.Equal(stockBefore, await StockOfAsync(variant));
        Assert.Equal(1, await OrderCountAsync(variant));
    }

    [Fact]
    public async Task Not_enough_stock_refuses_the_order_and_changes_nothing()
    {
        var scarce = await NewVariantAsync(price: 100m, stock: 1);
        var plenty = await NewVariantAsync(price: 100m, stock: 10);
        var plentyLedger = await LedgerHighWaterAsync(plenty);

        var (result, _) = await PlaceAsync(new AdminOrderEntry(
            new[] { new AdminOrderEntryLine(plenty, 2), new AdminOrderEntryLine(scarce, 2) },
            Address(), null, null, false, null));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCodes.InsufficientStock, result.Error!.Code);
        Assert.Contains("Only 1 remaining", result.Error.Message);
        // The first line was deducted before the second failed: the transaction must have undone it.
        Assert.Equal(10, await StockOfAsync(plenty));
        Assert.Equal(1, await StockOfAsync(scarce));
        Assert.Empty(await LedgerSinceAsync(plenty, plentyLedger));
        Assert.Equal(0, await OrderCountAsync(scarce));
    }

    [Fact]
    public async Task Submitting_the_same_form_twice_returns_the_same_order_and_takes_stock_once()
    {
        var variant = await NewVariantAsync(price: 100m, stock: 5);
        var adminId = (await CreateUserAsync($"entry-admin-{Guid.NewGuid():N}@example.com", admin: true)).UserId;
        var submission = NewSubmissionId();

        var (first, _) = await PlaceAsync(Entry(variant, quantity: 2), adminId, submission);
        var (second, _) = await PlaceAsync(Entry(variant, quantity: 2), adminId, submission);

        Assert.True(first.IsSuccess && second.IsSuccess);
        Assert.False(first.Value!.IsReplay);
        Assert.True(second.Value!.IsReplay);
        Assert.Equal(first.Value.Order.Id, second.Value.Order.Id);
        Assert.Equal(3, await StockOfAsync(variant));
        Assert.Equal(1, await OrderCountAsync(variant));

        // The same form id carrying a different order is not a replay.
        var (different, _) = await PlaceAsync(Entry(variant, quantity: 1), adminId, submission);
        Assert.False(different.IsSuccess);
        Assert.Equal(ErrorCodes.IdempotencyKeyReuse, different.Error!.Code);
        Assert.Equal(3, await StockOfAsync(variant));
    }

    [Fact]
    public async Task Concurrent_submissions_of_the_last_unit_sell_it_once()
    {
        var variant = await NewVariantAsync(price: 100m, stock: 1);
        var adminId = (await CreateUserAsync($"entry-admin-{Guid.NewGuid():N}@example.com", admin: true)).UserId;

        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
            (await PlaceAsync(Entry(variant), adminId)).Result));

        Assert.Equal(1, results.Count(result => result.IsSuccess));
        Assert.Equal(0, await StockOfAsync(variant));
        Assert.Equal(1, await OrderCountAsync(variant));
    }

    [Fact]
    public async Task An_order_for_an_existing_customer_appears_in_their_own_history_but_an_admin_or_unknown_account_is_refused()
    {
        var variant = await NewVariantAsync(price: 100m, stock: 10);
        var (customerId, email, password) = await CreateUserAsync($"cust-{Guid.NewGuid():N}@example.com");

        var (placed, _) = await PlaceAsync(Entry(variant, customerId: customerId));

        Assert.True(placed.IsSuccess, placed.Error?.Message);
        Assert.Equal(customerId, placed.Value!.Order.CustomerId);
        Assert.Equal(email, placed.Value.Order.CustomerEmail);

        var customer = NewSession();
        await customer.LoginAsync(email, password);
        var history = await customer.Client.GetAsync("/api/v1/customer/orders");
        Assert.Equal(HttpStatusCode.OK, history.StatusCode);
        var listed = (await ApiSession.ReadJsonAsync(history))["orders"]!.AsArray()
            .Select(order => order!["id"]!.GetValue<string>());
        Assert.Contains(placed.Value.Order.Id, listed);

        var anotherAdmin = (await CreateUserAsync($"adm-{Guid.NewGuid():N}@example.com", admin: true)).UserId;
        foreach (var refused in new[] { anotherAdmin, "no-such-user" })
        {
            var (result, _) = await PlaceAsync(Entry(variant, customerId: refused));
            Assert.False(result.IsSuccess);
            Assert.True(result.Error!.Fields!.ContainsKey("customerId"));
        }

        Assert.Equal(1, await OrderCountAsync(variant));
    }

    [Fact]
    public async Task Mistakes_are_reported_by_field_and_nothing_is_written()
    {
        var variant = await NewVariantAsync(price: 100m, stock: 5);
        var longName = new string('A', 201);

        var (badAddress, _) = await PlaceAsync(Entry(variant, address: Address(longName, "12345")));
        Assert.False(badAddress.IsSuccess);
        Assert.True(badAddress.Error!.Fields!.ContainsKey("shippingAddress.mobileNumber"));
        Assert.True(badAddress.Error.Fields.ContainsKey("shippingAddress.fullName"));

        var (noItems, _) = await PlaceAsync(new AdminOrderEntry(Array.Empty<AdminOrderEntryLine>(), Address(), null, null, false, null));
        Assert.True(noItems.Error!.Fields!.ContainsKey("items"));

        var (zero, _) = await PlaceAsync(Entry(variant, quantity: 0));
        Assert.True(zero.Error!.Fields!.ContainsKey("items[0].quantity"));

        var (badId, _) = await PlaceAsync(Entry(variant), submissionId: "short");
        Assert.True(badId.Error!.Fields!.ContainsKey("submissionId"));

        Assert.Equal(5, await StockOfAsync(variant));
        Assert.Equal(0, await OrderCountAsync(variant));
    }

    [Fact]
    public async Task An_item_that_is_archived_or_switched_off_cannot_be_ordered()
    {
        var admin = await NewAdminAsync();
        var sku = UniqueSku();
        var product = await CreateProductAsync(
            admin, UniqueName("Retired"), 100m, VariantPayload(null, sku, 100m, 5));
        var variantId = product["variants"]![0]!["id"]!.GetValue<string>();

        var archive = await admin.SendAsync(HttpMethod.Delete, $"/api/v1/admin/products/{product["id"]!.GetValue<string>()}");
        Assert.Equal(HttpStatusCode.OK, archive.StatusCode);

        var (result, _) = await PlaceAsync(Entry(variantId));

        Assert.False(result.IsSuccess);
        Assert.Contains("no longer available", result.Error!.Message);
        Assert.Equal(5, await StockOfAsync(variantId));
    }
}
