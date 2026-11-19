using System.Net;
using System.Text.Json.Nodes;
using LumaBeauty.IntegrationTests.Infrastructure;

namespace LumaBeauty.IntegrationTests;

/// <summary>A-27: customer cancellation matrix. Stock is restored exactly once, with an audit row; terminal states are 409.</summary>
public sealed class CustomerCancellationTests : CustomerTestBase
{
    private const int Stock = 10;
    private const int Quantity = 2;

    public CustomerCancellationTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private sealed record Placed(
        ApiSession Customer, ApiSession Admin, TestProduct Product, string OrderId, long LedgerStart);

    private async Task<Placed> PlaceAsync(string? coupon = null)
    {
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);
        var product = await CreateProductAsync(admin, price: 200m, stock: Stock);
        var ledgerStart = await LedgerHighWaterAsync(product.VariantId);
        var (customer, _) = await NewLoggedInSessionAsync();

        var order = await PlaceOrderOkAsync(customer, new[] { (product.VariantId, Quantity) }, coupon);
        Assert.Equal(Stock - Quantity, await StockOfAsync(product.VariantId));
        return new Placed(customer, admin, product, order["id"]!.GetValue<string>(), ledgerStart);
    }

    private static async Task<HttpResponseMessage> CancelAsync(ApiSession session, string orderId)
    {
        await session.RefreshCsrfAsync();
        return await session.SendAsync(HttpMethod.Post, $"/api/v1/orders/{orderId}/cancel");
    }

    private static async Task SetStatusAsync(ApiSession admin, string orderId, string status)
    {
        await admin.RefreshCsrfAsync();
        var response = await admin.SendAsync(
            HttpMethod.Patch, $"/api/v1/admin/orders/{orderId}/status", new { status });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<JsonNode> ReadOrderAsync(ApiSession session, string orderId)
    {
        var response = await session.Client.GetAsync($"/api/v1/orders/{orderId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ApiSession.ReadJsonAsync(response))["order"]!;
    }

    /// <summary>Order placement deducted <see cref="Quantity"/>; exactly one restore row of the same size follows.</summary>
    private async Task AssertDeductedThenRestoredOnceAsync(Placed placed)
    {
        var rows = await LedgerSinceAsync(placed.Product.VariantId, placed.LedgerStart);
        Assert.Equal(2, rows.Count);
        Assert.Equal(-Quantity, rows[0].Delta);
        Assert.Equal(Quantity, rows[1].Delta);
        Assert.All(rows, row => Assert.Equal(placed.OrderId, row.OrderId));
        AssertLedgerChain(rows, Stock, Stock);
        Assert.Equal(Stock, await StockOfAsync(placed.Product.VariantId));
    }

    [Fact]
    public async Task Pending_order_cancel_restores_stock_once_with_an_audit_row_and_keeps_coupon_usage()
    {
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);
        var coupon = await CreateCouponAsync(admin, NewCouponCode(), usageLimit: 5, percent: 10m);
        var placed = await PlaceAsync(coupon);
        Assert.Equal(1, await CouponUsageAsync(coupon));

        var response = await CancelAsync(placed.Customer, placed.OrderId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var order = (await ApiSession.ReadJsonAsync(response))["order"]!;
        Assert.Equal("Cancelled", order["status"]!.GetValue<string>());
        Assert.Equal("Unpaid", order["paymentStatus"]!.GetValue<string>());
        Assert.True(order["stockRestored"]!.GetValue<bool>());
        var history = order["statusHistory"]!.AsArray();
        Assert.Equal("Pending", history[0]!["status"]!.GetValue<string>());
        Assert.Equal("Cancelled", history[^1]!["status"]!.GetValue<string>());
        Assert.Equal("Cancelled by customer", history[^1]!["note"]!.GetValue<string>());

        await AssertDeductedThenRestoredOnceAsync(placed);
        Assert.Equal(1, await CouponUsageAsync(coupon)); // lifetime usage is never restored
        Assert.Equal(
            1,
            await ScalarAsync<int>(
                "SELECT COUNT(*) FROM DiscountRedemptions WHERE OrderId = @id", ("@id", placed.OrderId)));

        var reread = await ReadOrderAsync(placed.Customer, placed.OrderId);
        Assert.Equal("Cancelled", reread["status"]!.GetValue<string>());
        Assert.True(reread["stockRestored"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Confirmed_order_cancel_restores_stock_once_with_an_audit_row()
    {
        var placed = await PlaceAsync();
        await SetStatusAsync(placed.Admin, placed.OrderId, "Confirmed");

        var response = await CancelAsync(placed.Customer, placed.OrderId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var order = (await ApiSession.ReadJsonAsync(response))["order"]!;
        Assert.Equal("Cancelled", order["status"]!.GetValue<string>());
        Assert.True(order["stockRestored"]!.GetValue<bool>());
        Assert.Equal(
            new[] { "Pending", "Confirmed", "Cancelled" },
            order["statusHistory"]!.AsArray().Select(entry => entry!["status"]!.GetValue<string>()).ToArray());
        await AssertDeductedThenRestoredOnceAsync(placed);
    }

    [Theory]
    [InlineData("Shipped")]
    [InlineData("OutForDelivery")]
    [InlineData("Delivered")]
    public async Task Shipped_or_later_order_cannot_be_cancelled_and_nothing_changes(string status)
    {
        var placed = await PlaceAsync();
        await SetStatusAsync(placed.Admin, placed.OrderId, "Confirmed");
        await SetStatusAsync(placed.Admin, placed.OrderId, "Shipped");
        if (status is "OutForDelivery" or "Delivered")
        {
            await SetStatusAsync(placed.Admin, placed.OrderId, "OutForDelivery");
        }
        if (status == "Delivered")
        {
            await SetStatusAsync(placed.Admin, placed.OrderId, "Delivered");
        }

        var response = await CancelAsync(placed.Customer, placed.OrderId);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await ApiSession.ReadJsonAsync(response);
        Assert.Equal("InvalidOrderTransition", problem["errorCode"]!.GetValue<string>());
        Assert.Equal(status, problem["context"]!["from"]!.GetValue<string>());
        Assert.Equal("Cancelled", problem["context"]!["to"]!.GetValue<string>());

        var order = await ReadOrderAsync(placed.Customer, placed.OrderId);
        Assert.Equal(status, order["status"]!.GetValue<string>());
        Assert.False(order["stockRestored"]!.GetValue<bool>());
        Assert.Equal(Stock - Quantity, await StockOfAsync(placed.Product.VariantId));
        var rows = await LedgerSinceAsync(placed.Product.VariantId, placed.LedgerStart);
        Assert.Single(rows);
        Assert.Equal(-Quantity, rows[0].Delta);
    }

    [Fact]
    public async Task Collected_order_cannot_be_cancelled()
    {
        var placed = await PlaceAsync();
        await SetStatusAsync(placed.Admin, placed.OrderId, "Confirmed");
        await SetStatusAsync(placed.Admin, placed.OrderId, "Shipped");
        await placed.Admin.RefreshCsrfAsync();
        var collected = await placed.Admin.SendAsync(
            HttpMethod.Post, $"/api/v1/admin/orders/{placed.OrderId}/payment/collect", new { amount = 450m });
        Assert.Equal(HttpStatusCode.OK, collected.StatusCode);

        var response = await CancelAsync(placed.Customer, placed.OrderId);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("PaymentCollectedCannotCancel", await ErrorCodeOfAsync(response));
        var order = await ReadOrderAsync(placed.Customer, placed.OrderId);
        Assert.Equal("Shipped", order["status"]!.GetValue<string>());
        Assert.Equal("Collected", order["paymentStatus"]!.GetValue<string>());
        Assert.Equal(Stock - Quantity, await StockOfAsync(placed.Product.VariantId));
    }

    [Fact]
    public async Task Repeated_cancel_is_a_conflict_and_restores_nothing_more()
    {
        var placed = await PlaceAsync();
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(placed.Customer, placed.OrderId)).StatusCode);

        var repeat = await CancelAsync(placed.Customer, placed.OrderId);

        Assert.Equal(HttpStatusCode.Conflict, repeat.StatusCode);
        Assert.Equal("InvalidOrderTransition", await ErrorCodeOfAsync(repeat));
        await AssertDeductedThenRestoredOnceAsync(placed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancellations_forced_to_contend_write_exactly_one_restore_row(bool adminAmongThem)
    {
        var placed = await PlaceAsync();
        await placed.Customer.RefreshCsrfAsync();
        await placed.Admin.RefreshCsrfAsync();

        Func<Task<HttpResponseMessage>> customerCancel = () =>
            placed.Customer.SendAsync(HttpMethod.Post, $"/api/v1/orders/{placed.OrderId}/cancel");
        Func<Task<HttpResponseMessage>> adminCancel = () => placed.Admin.SendAsync(
            HttpMethod.Patch, $"/api/v1/admin/orders/{placed.OrderId}/status", new { status = "Cancelled" });
        var contenders = adminAmongThem
            ? new[] { customerCancel, adminCancel, customerCancel }
            : new[] { customerCancel, customerCancel, customerCancel };

        // Every cancellation has read the order as cancellable and is parked on its row; they are released together.
        var running = new List<Task<HttpResponseMessage>>();
        await using (var gate = await RowLockGate.HoldOrderAsync(Fixture.ApplicationConnectionString, placed.OrderId))
        {
            for (var queued = 0; queued < contenders.Length; queued++)
            {
                running.Add(contenders[queued]());
                await gate.WaitForBlockedAsync(queued + 1);
            }

            await gate.ReleaseAsync();
        }

        var responses = await Task.WhenAll(running);

        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.OK));
        foreach (var loser in responses.Where(response => response.StatusCode != HttpStatusCode.OK))
        {
            Assert.Equal(HttpStatusCode.Conflict, loser.StatusCode);
            Assert.Equal("InvalidOrderTransition", await ErrorCodeOfAsync(loser));
        }

        await AssertDeductedThenRestoredOnceAsync(placed);
        Assert.Equal(
            1,
            await ScalarAsync<int>(
                "SELECT COUNT(*) FROM OrderStatusHistory WHERE OrderId = @id AND Status = 'Cancelled'",
                ("@id", placed.OrderId)));
    }

    [Fact]
    public async Task Admin_cancellation_followed_by_a_customer_cancel_restores_stock_only_once()
    {
        var placed = await PlaceAsync();
        await SetStatusAsync(placed.Admin, placed.OrderId, "Cancelled");
        Assert.Equal(Stock, await StockOfAsync(placed.Product.VariantId));

        var response = await CancelAsync(placed.Customer, placed.OrderId);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("InvalidOrderTransition", await ErrorCodeOfAsync(response));
        await AssertDeductedThenRestoredOnceAsync(placed);
    }

    [Fact]
    public async Task Only_the_owning_signed_in_customer_can_cancel()
    {
        var placed = await PlaceAsync();
        var (stranger, _) = await NewLoggedInSessionAsync();
        var guest = NewSession();
        await guest.CreateGuestSessionAsync();

        var asStranger = await CancelAsync(stranger, placed.OrderId);
        Assert.Equal(HttpStatusCode.NotFound, asStranger.StatusCode);
        Assert.Equal("NotFound", await ErrorCodeOfAsync(asStranger));

        await guest.RefreshCsrfAsync();
        var asGuest = await guest.SendAsync(HttpMethod.Post, $"/api/v1/orders/{placed.OrderId}/cancel");
        Assert.Equal(HttpStatusCode.Unauthorized, asGuest.StatusCode);

        var asVisitor = NewSession();
        await asVisitor.RefreshCsrfAsync();
        var anonymous = await asVisitor.SendAsync(HttpMethod.Post, $"/api/v1/orders/{placed.OrderId}/cancel");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        var order = await ReadOrderAsync(placed.Customer, placed.OrderId);
        Assert.Equal("Pending", order["status"]!.GetValue<string>());
        Assert.Equal(Stock - Quantity, await StockOfAsync(placed.Product.VariantId));
    }

    [Fact]
    public async Task A_customer_cannot_cancel_a_guest_order()
    {
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);
        var product = await CreateProductAsync(admin, price: 200m, stock: Stock);
        var guest = NewSession();
        await guest.CreateGuestSessionAsync();
        var guestOrderId = (await PlaceOrderOkAsync(guest, new[] { (product.VariantId, 1) }))["id"]!.GetValue<string>();
        var (customer, _) = await NewLoggedInSessionAsync();

        var response = await CancelAsync(customer, guestOrderId);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(Stock - 1, await StockOfAsync(product.VariantId));
    }
}
