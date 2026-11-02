using System.Net;
using LumaBeauty.IntegrationTests.Infrastructure;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// Conservation of stock, coupon usage and order state under real contention on SQL Server. Each test parks
/// the competing requests on one row with a <see cref="RowLockGate"/>, waits until SQL Server itself reports
/// them blocked, then releases them together; the order in which they queue is enumerated explicitly, so the
/// outcome never depends on scheduling luck.
/// </summary>
public sealed class ConcurrencyInvariantTests : ApiTestBase
{
    public ConcurrencyInvariantTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    public static TheoryData<int, int, int> ArrivalOrders => new()
    {
        { 0, 1, 2 }, { 0, 2, 1 }, { 1, 0, 2 }, { 1, 2, 0 }, { 2, 0, 1 }, { 2, 1, 0 }
    };

    private async Task<(ApiSession Session, string OrderId)> PlaceOrderAsync(string variantId, int quantity)
    {
        var items = new[] { (variantId, quantity) };
        var (session, token) = await QuotedBuyerAsync(items);
        var response = await session.PlaceOrderAsync(token, NewIdempotencyKey(), items);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var body = await ApiSession.ReadJsonAsync(response);
        return (session, body["order"]!["id"]!.GetValue<string>());
    }

    [Theory]
    [MemberData(nameof(ArrivalOrders))]
    public async Task Checkout_cancellation_and_stock_administration_conserve_stock_for_every_arrival_order(
        int first, int second, int third)
    {
        const string variant = "var-1-1";
        await SetStockAsync(variant, 30);

        var (customer, orderToCancel) = await PlaceOrderAsync(variant, 2);
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);
        var buyItems = new[] { (variant, 3) };
        var (buyer, buyToken) = await QuotedBuyerAsync(buyItems);
        await customer.RefreshCsrfAsync();
        var productId = await ProductIdOfAsync(variant);
        await admin.RefreshCsrfAsync();

        var startStock = await StockOfAsync(variant);
        var mark = await LedgerHighWaterAsync(variant);

        Func<Task<HttpResponseMessage>>[] operations =
        {
            () => buyer.PlaceOrderAsync(buyToken, NewIdempotencyKey(), buyItems),
            () => customer.SendAsync(HttpMethod.Post, $"/api/v1/orders/{orderToCancel}/cancel"),
            () => admin.SendAsync(
                HttpMethod.Post,
                "/api/v1/admin/inventory/adjust",
                new { productId, variantId = variant, delta = 5, reason = "restock" })
        };
        var expected = new[] { HttpStatusCode.Created, HttpStatusCode.OK, HttpStatusCode.OK };

        var arrival = new[] { first, second, third };
        var running = new Dictionary<int, Task<HttpResponseMessage>>();

        await using (var gate = await RowLockGate.HoldVariantAsync(Fixture.ApplicationConnectionString, variant))
        {
            for (var position = 0; position < arrival.Length; position++)
            {
                running[arrival[position]] = operations[arrival[position]]();
                await gate.WaitForBlockedAsync(position + 1);
            }

            await gate.ReleaseAsync();
        }

        foreach (var (operation, task) in running)
        {
            var response = await task;
            Assert.True(
                expected[operation] == response.StatusCode,
                $"Operation {operation} (arrival {string.Join(",", arrival)}) returned {response.StatusCode}: " +
                await response.Content.ReadAsStringAsync());
        }

        // -3 bought, +2 restored by the cancellation (exactly once), +5 administered.
        var finalStock = await StockOfAsync(variant);
        Assert.Equal(startStock - 3 + 2 + 5, finalStock);

        var ledger = await LedgerSinceAsync(variant, mark);
        Assert.Equal(3, ledger.Count);
        AssertLedgerChain(ledger, startStock, finalStock);
        Assert.Equal(
            new[] { "Order cancelled", "Order placed", "restock" },
            ledger.Select(row => row.Reason).Order().ToArray());

        // Purchase and cancellation rows point at their orders; the cancelled order is cancelled exactly once.
        Assert.All(
            ledger.Where(row => row.Reason is "Order placed" or "Order cancelled"),
            row => Assert.NotNull(row.OrderId));
        Assert.Equal(orderToCancel, ledger.Single(row => row.Reason == "Order cancelled").OrderId);
        Assert.Equal(
            1,
            await ScalarAsync<int>(
                "SELECT COUNT(*) FROM OrderStatusHistory WHERE OrderId = @id AND Status = 'Cancelled'",
                ("@id", orderToCancel)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Shipping_and_cancelling_the_same_order_has_exactly_one_winner(bool shipFirst)
    {
        const string variant = "var-1-3";
        await SetStockAsync(variant, 30);

        var (customer, orderId) = await PlaceOrderAsync(variant, 2);
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);
        await admin.RefreshCsrfAsync();
        var confirmed = await admin.SendAsync(
            HttpMethod.Patch, $"/api/v1/admin/orders/{orderId}/status", new { status = "Confirmed", note = "paid" });
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        await customer.RefreshCsrfAsync();

        var stockWithOrderOpen = await StockOfAsync(variant);

        Func<Task<HttpResponseMessage>> ship = () => admin.SendAsync(
            HttpMethod.Patch, $"/api/v1/admin/orders/{orderId}/status", new { status = "Shipped", note = "courier" });
        Func<Task<HttpResponseMessage>> cancel = () => customer.SendAsync(
            HttpMethod.Post, $"/api/v1/orders/{orderId}/cancel");

        Task<HttpResponseMessage> shipping;
        Task<HttpResponseMessage> cancelling;

        await using (var gate = await RowLockGate.HoldOrderAsync(Fixture.ApplicationConnectionString, orderId))
        {
            if (shipFirst)
            {
                shipping = ship();
                await gate.WaitForBlockedAsync(1);
                cancelling = cancel();
            }
            else
            {
                cancelling = cancel();
                await gate.WaitForBlockedAsync(1);
                shipping = ship();
            }

            await gate.WaitForBlockedAsync(2);
            await gate.ReleaseAsync();
        }

        var shipResponse = await shipping;
        var cancelResponse = await cancelling;

        var winners = new[] { shipResponse, cancelResponse }.Count(response => response.StatusCode == HttpStatusCode.OK);
        Assert.Equal(1, winners);

        var losing = shipResponse.StatusCode == HttpStatusCode.OK ? cancelResponse : shipResponse;
        Assert.Equal(HttpStatusCode.Conflict, losing.StatusCode);
        Assert.Equal("InvalidOrderTransition", (await ApiSession.ReadJsonAsync(losing))["errorCode"]!.GetValue<string>());

        var status = await ScalarAsync<string>("SELECT Status FROM Orders WHERE Id = @id", ("@id", orderId));
        var restoredFlag = await ScalarAsync<bool>("SELECT StockRestored FROM Orders WHERE Id = @id", ("@id", orderId));
        var finalStock = await StockOfAsync(variant);
        var terminalHistory = await ScalarAsync<int>(
            "SELECT COUNT(*) FROM OrderStatusHistory WHERE OrderId = @id AND Status IN ('Shipped', 'Cancelled')",
            ("@id", orderId));

        Assert.Equal(1, terminalHistory);
        if (shipResponse.StatusCode == HttpStatusCode.OK)
        {
            Assert.Equal("Shipped", status);
            Assert.False(restoredFlag);
            Assert.Equal(stockWithOrderOpen, finalStock);
        }
        else
        {
            Assert.Equal("Cancelled", status);
            Assert.True(restoredFlag);
            Assert.Equal(stockWithOrderOpen + 2, finalStock);
        }
    }

    [Fact]
    public async Task Coupon_usage_limit_holds_under_concurrent_checkout_and_every_loser_rolls_back()
    {
        // Each buyer takes a different variant so the stock deductions do not queue behind one another and
        // all of them reach the coupon's usage counter after having deducted their own stock.
        string[] variants = { "var-1-1", "var-1-2", "var-1-3", "var-2-1" };
        const int limit = 2;

        foreach (var variant in variants)
        {
            await SetStockAsync(variant, 20);
        }

        var (admin, _) = await NewLoggedInSessionAsync(admin: true);
        var code = await CreateCouponAsync(admin, $"RACE{Guid.NewGuid():N}"[..12].ToUpperInvariant(), limit);

        var prepared = new List<(string Variant, ApiSession Session, string Token)>();
        foreach (var variant in variants)
        {
            var (session, token) = await QuotedBuyerAsync(new[] { (variant, 1) }, code);
            prepared.Add((variant, session, token));
        }

        var ordersBefore = await OrderCountAsync();
        var auditBefore = await ScalarAsync<int>("SELECT COUNT(*) FROM InventoryAdjustments");
        var keysBefore = await ScalarAsync<int>("SELECT COUNT(*) FROM CheckoutIdempotency");

        Task<HttpResponseMessage>[] attempts;
        await using (var gate = await RowLockGate.HoldDiscountAsync(Fixture.ApplicationConnectionString, code))
        {
            attempts = prepared
                .Select((buyer, index) => buyer.Session.PlaceOrderAsync(
                    buyer.Token,
                    NewIdempotencyKey(),
                    new[] { (buyer.Variant, 1) },
                    code,
                    testOperation: $"buyer-{index}"))
                .ToArray();

            // Every buyer has already deducted its stock and is parked on the coupon's usage counter.
            await gate.WaitForBlockedAsync(variants.Length);
            await gate.ReleaseAsync();
        }

        var responses = await Task.WhenAll(attempts);
        var won = responses.Select(response => response.StatusCode == HttpStatusCode.Created).ToArray();

        Assert.Equal(limit, won.Count(winner => winner));
        for (var i = 0; i < responses.Length; i++)
        {
            if (!won[i])
            {
                Assert.Equal(
                    "CouponNotApplicable",
                    (await ApiSession.ReadJsonAsync(responses[i]))["errorCode"]!.GetValue<string>());
            }

            // Winners keep their deduction; losers deducted stock and then failed, so it must be restored.
            Assert.Equal(won[i] ? 19 : 20, await StockOfAsync(prepared[i].Variant));
        }

        Assert.Equal(limit, await CouponUsageAsync(code));
        Assert.Equal(ordersBefore + limit, await OrderCountAsync());
        Assert.Equal(
            auditBefore + limit, await ScalarAsync<int>("SELECT COUNT(*) FROM InventoryAdjustments"));
        Assert.Equal(keysBefore + limit, await ScalarAsync<int>("SELECT COUNT(*) FROM CheckoutIdempotency"));
        Assert.Equal(
            limit,
            await ScalarAsync<int>("SELECT COUNT(*) FROM DiscountRedemptions WHERE Code = @c", ("@c", code)));
    }

    [Fact]
    public async Task Concurrent_delta_adjustments_commute_and_are_both_audited()
    {
        const string variant = "var-2-1";
        await SetStockAsync(variant, 20);
        var (adminOne, _) = await NewLoggedInSessionAsync(admin: true);
        var (adminTwo, _) = await NewLoggedInSessionAsync(admin: true);
        var productId = await ProductIdOfAsync(variant);
        await adminOne.RefreshCsrfAsync();
        await adminTwo.RefreshCsrfAsync();
        var mark = await LedgerHighWaterAsync(variant);

        Task<HttpResponseMessage> increase;
        Task<HttpResponseMessage> decrease;
        await using (var gate = await RowLockGate.HoldVariantAsync(Fixture.ApplicationConnectionString, variant))
        {
            increase = adminOne.SendAsync(
                HttpMethod.Post, "/api/v1/admin/inventory/adjust", new { productId, variantId = variant, delta = 3, reason = "delivery" });
            await gate.WaitForBlockedAsync(1);
            decrease = adminTwo.SendAsync(
                HttpMethod.Post, "/api/v1/admin/inventory/adjust", new { productId, variantId = variant, delta = -2, reason = "damaged" });
            await gate.WaitForBlockedAsync(2);
            await gate.ReleaseAsync();
        }

        Assert.Equal(HttpStatusCode.OK, (await increase).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await decrease).StatusCode);

        Assert.Equal(21, await StockOfAsync(variant));
        var ledger = await LedgerSinceAsync(variant, mark);
        Assert.Equal(2, ledger.Count);
        AssertLedgerChain(ledger, 20, 21);
    }

    [Fact]
    public async Task Concurrent_absolute_adjustments_with_the_same_version_apply_exactly_one()
    {
        const string variant = "var-3-1";
        await SetStockAsync(variant, 20);
        var (adminOne, _) = await NewLoggedInSessionAsync(admin: true);
        var (adminTwo, _) = await NewLoggedInSessionAsync(admin: true);
        var productId = await ProductIdOfAsync(variant);

        var versionSeenByOne = await AdminVariantVersionAsync(adminOne, productId, variant);
        var versionSeenByTwo = await AdminVariantVersionAsync(adminTwo, productId, variant);
        Assert.Equal(versionSeenByOne, versionSeenByTwo);

        var mark = await LedgerHighWaterAsync(variant);

        Task<HttpResponseMessage> one;
        Task<HttpResponseMessage> two;
        await using (var gate = await RowLockGate.HoldVariantAsync(Fixture.ApplicationConnectionString, variant))
        {
            one = adminOne.SendAsync(
                HttpMethod.Post,
                "/api/v1/admin/inventory/adjust",
                new { productId, variantId = variant, newStock = 50, expectedVersion = versionSeenByOne, reason = "count A" });
            await gate.WaitForBlockedAsync(1);
            two = adminTwo.SendAsync(
                HttpMethod.Post,
                "/api/v1/admin/inventory/adjust",
                new { productId, variantId = variant, newStock = 7, expectedVersion = versionSeenByTwo, reason = "count B" });
            await gate.WaitForBlockedAsync(2);
            await gate.ReleaseAsync();
        }

        var responses = new[] { await one, await two };
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.OK));
        var loser = responses.Single(response => response.StatusCode != HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.Conflict, loser.StatusCode);
        Assert.Equal("InventoryConflict", (await ApiSession.ReadJsonAsync(loser))["errorCode"]!.GetValue<string>());

        var winnerValue = responses[0].StatusCode == HttpStatusCode.OK ? 50 : 7;
        Assert.Equal(winnerValue, await StockOfAsync(variant));
        var ledger = await LedgerSinceAsync(variant, mark);
        Assert.Single(ledger);
        AssertLedgerChain(ledger, 20, winnerValue);
    }

    private static async Task<string> AdminVariantVersionAsync(ApiSession admin, string productId, string variantId)
    {
        var response = await admin.Client.GetAsync($"/api/v1/admin/products/{productId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ApiSession.ReadJsonAsync(response);

        var variant = body["product"]!["variants"]!.AsArray()
            .Single(item => item!["id"]!.GetValue<string>() == variantId)!;
        var version = variant["version"]?.GetValue<string>();
        Assert.False(string.IsNullOrEmpty(version), "Admin reads must expose the variant version.");
        return version!;
    }
}
