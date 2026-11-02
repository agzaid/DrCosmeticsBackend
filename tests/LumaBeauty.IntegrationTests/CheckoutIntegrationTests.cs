using System.Net;
using LumaBeauty.IntegrationTests.Infrastructure;

namespace LumaBeauty.IntegrationTests;

public sealed class CheckoutIntegrationTests : ApiTestBase
{
    public CheckoutIntegrationTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task Place_order_commits_order_and_deducts_stock()
    {
        var (session, _) = await NewLoggedInSessionAsync();
        var quote = await session.QuoteAsync(new[] { ("var-1-2", 1) });
        var token = quote["quoteToken"]!.GetValue<string>();

        var before = await StockOfAsync("var-1-2");
        var response = await session.PlaceOrderAsync(token, NewIdempotencyKey(), new[] { ("var-1-2", 1) });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await ApiSession.ReadJsonAsync(response);
        Assert.False(body["isDuplicate"]!.GetValue<bool>());
        Assert.Equal(430m, (decimal)body["order"]!["total"]!);
        Assert.Equal("Pending", body["order"]!["status"]!.GetValue<string>());
        Assert.Equal("Unpaid", body["order"]!["paymentStatus"]!.GetValue<string>());
        Assert.Equal("EGP", body["order"]!["currency"]!.GetValue<string>());
        Assert.Equal(before - 1, await StockOfAsync("var-1-2"));

        var orderId = body["order"]!["id"]!.GetValue<string>();
        var fetch = await session.Client.GetAsync($"/api/v1/orders/{orderId}");
        Assert.Equal(HttpStatusCode.OK, fetch.StatusCode);
    }

    [Fact]
    public async Task Replay_with_same_key_returns_original_order_and_no_new_side_effects()
    {
        var (session, _) = await NewLoggedInSessionAsync();
        var quote = await session.QuoteAsync(new[] { ("var-1-3", 1) });
        var token = quote["quoteToken"]!.GetValue<string>();
        var key = NewIdempotencyKey();
        var items = new[] { ("var-1-3", 1) };

        var first = await session.PlaceOrderAsync(token, key, items);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var firstOrderId = (await ApiSession.ReadJsonAsync(first))["order"]!["id"]!.GetValue<string>();
        var stockAfterFirst = await StockOfAsync("var-1-3");
        var ordersAfterFirst = await OrderCountAsync();

        var replay = await session.PlaceOrderAsync(token, key, items);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var replayBody = await ApiSession.ReadJsonAsync(replay);
        Assert.True(replayBody["isDuplicate"]!.GetValue<bool>());
        Assert.Equal(firstOrderId, replayBody["order"]!["id"]!.GetValue<string>());
        Assert.Equal(stockAfterFirst, await StockOfAsync("var-1-3"));
        Assert.Equal(ordersAfterFirst, await OrderCountAsync());
    }

    [Fact]
    public async Task Same_key_with_different_payload_conflicts()
    {
        var (session, _) = await NewLoggedInSessionAsync();
        var quote = await session.QuoteAsync(new[] { ("var-1-1", 1) });
        var token = quote["quoteToken"]!.GetValue<string>();
        var key = NewIdempotencyKey();

        var first = await session.PlaceOrderAsync(token, key, new[] { ("var-1-1", 1) });
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var ordersAfterFirst = await OrderCountAsync();
        var conflict = await session.PlaceOrderAsync(token, key, new[] { ("var-1-1", 2) });

        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        var body = await ApiSession.ReadJsonAsync(conflict);
        Assert.Equal("IdempotencyKeyReuse", body["errorCode"]!.GetValue<string>());
        Assert.Equal(ordersAfterFirst, await OrderCountAsync());
    }

    [Fact]
    public async Task Failing_second_line_rolls_back_the_first_deduction()
    {
        // The first line (with a coupon) is deducted, then the second line cannot be fulfilled.
        await SetStockAsync("var-1-1", 20);
        await SetStockAsync("var-1-3", 5);
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);
        var coupon = await CreateCouponAsync(admin, $"LINE{Guid.NewGuid():N}"[..12].ToUpperInvariant(), 5);
        var items = new[] { ("var-1-1", 1), ("var-1-3", 99) };
        var (session, token) = await QuotedBuyerAsync(items, coupon);
        var key = NewIdempotencyKey();

        var before = await SnapshotAsync(coupon);
        var response = await session.PlaceOrderAsync(token, key, items, coupon);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await ApiSession.ReadJsonAsync(response);
        Assert.Equal("InsufficientStock", body["errorCode"]!.GetValue<string>());
        Assert.Equal("var-1-3", body["context"]!["variantId"]!.GetValue<string>());

        // No partial stock, coupon, audit, order or idempotency change.
        Assert.Equal(before, await SnapshotAsync(coupon));

        // The reservation went with the transaction, so the same key is immediately usable again.
        await SetStockAsync("var-1-3", 120);
        var retried = await session.PlaceOrderAsync(token, key, items, coupon);
        Assert.Equal(HttpStatusCode.Created, retried.StatusCode);
        var after = await SnapshotAsync(coupon);
        Assert.Equal(before.Orders + 1, after.Orders);
        Assert.Equal(before.CouponUsage + 1, after.CouponUsage);
        Assert.Equal(before.Reservations + 1, after.Reservations);
        Assert.Equal(before.AuditRows + 2, after.AuditRows);
    }

    private sealed record SideEffects(
        int FirstLineStock, int SecondLineStock, int Orders, int CouponUsage, int Redemptions, int AuditRows, int Reservations);

    private async Task<SideEffects> SnapshotAsync(string coupon) => new(
        await StockOfAsync("var-1-1"),
        await StockOfAsync("var-1-3"),
        await OrderCountAsync(),
        await CouponUsageAsync(coupon),
        await ScalarAsync<int>("SELECT COUNT(*) FROM DiscountRedemptions"),
        await ScalarAsync<int>("SELECT COUNT(*) FROM InventoryAdjustments"),
        await ScalarAsync<int>("SELECT COUNT(*) FROM CheckoutIdempotency"));

    [Fact]
    public async Task Two_buyers_forced_to_contend_for_the_last_unit_produce_exactly_one_order()
    {
        const string variant = "var-1-2";
        await SetStockAsync(variant, 1);

        try
        {
            var items = new[] { (variant, 1) };
            var (buyerOne, tokenOne) = await QuotedBuyerAsync(items);
            var (buyerTwo, tokenTwo) = await QuotedBuyerAsync(items);
            var ordersBefore = await OrderCountAsync();
            var auditBefore = await ScalarAsync<int>("SELECT COUNT(*) FROM InventoryAdjustments");
            var keysBefore = await ScalarAsync<int>("SELECT COUNT(*) FROM CheckoutIdempotency");

            // Both checkouts are parked on the variant row, then released into the stock update together.
            Task<HttpResponseMessage> attemptOne;
            Task<HttpResponseMessage> attemptTwo;
            await using (var gate = await RowLockGate.HoldVariantAsync(Fixture.ApplicationConnectionString, variant))
            {
                attemptOne = buyerOne.PlaceOrderAsync(tokenOne, NewIdempotencyKey(), items, testOperation: "one");
                await gate.WaitForBlockedAsync(1);
                attemptTwo = buyerTwo.PlaceOrderAsync(tokenTwo, NewIdempotencyKey(), items, testOperation: "two");
                await gate.WaitForBlockedAsync(2);
                await gate.ReleaseAsync();
            }

            var results = await Task.WhenAll(attemptOne, attemptTwo);

            Assert.Equal(1, results.Count(response => response.StatusCode == HttpStatusCode.Created));
            Assert.Equal(1, results.Count(response => response.StatusCode == HttpStatusCode.Conflict));

            var loser = results.Single(response => response.StatusCode == HttpStatusCode.Conflict);
            var loserBody = await ApiSession.ReadJsonAsync(loser);
            Assert.Equal("InsufficientStock", loserBody["errorCode"]!.GetValue<string>());
            Assert.Equal(variant, loserBody["context"]!["variantId"]!.GetValue<string>());
            Assert.Equal(1, loserBody["context"]!["requested"]!.GetValue<int>());

            var winner = results.Single(response => response.StatusCode == HttpStatusCode.Created);
            var winnerOrder = (await ApiSession.ReadJsonAsync(winner))["order"]!;
            Assert.Equal(1, winnerOrder["items"]![0]!["quantity"]!.GetValue<int>());

            // One order, one deduction, one audit row, one durable key: the loser left nothing behind.
            Assert.Equal(0, await StockOfAsync(variant));
            Assert.Equal(ordersBefore + 1, await OrderCountAsync());
            Assert.Equal(auditBefore + 1, await ScalarAsync<int>("SELECT COUNT(*) FROM InventoryAdjustments"));
            Assert.Equal(keysBefore + 1, await ScalarAsync<int>("SELECT COUNT(*) FROM CheckoutIdempotency"));
        }
        finally
        {
            await SetStockAsync(variant, 11);
        }
    }

    [Fact]
    public async Task Quote_applies_coupon_cap_and_free_shipping_threshold()
    {
        var session = NewSession();

        // 3 x 380 = 1140: WELCOME15 would give 15% = 171, above its 150 cap, so the cap decides the discount.
        var capped = (await session.QuoteAsync(new[] { ("var-1-1", 3) }, "WELCOME15"))["quote"]!;
        Assert.Equal(1140m, (decimal)capped["subtotal"]!);
        Assert.Equal(150m, (decimal)capped["discountAmount"]!);
        Assert.Equal(0m, (decimal)capped["deliveryFee"]!);
        Assert.Equal(990m, (decimal)capped["total"]!);
        Assert.Equal("WELCOME15", capped["appliedDiscountCode"]!.GetValue<string>());

        // Control just under the cap: 2 x 380 = 760, 15% = 114 is applied uncapped.
        var uncapped = (await session.QuoteAsync(new[] { ("var-1-1", 2) }, "WELCOME15"))["quote"]!;
        Assert.Equal(760m, (decimal)uncapped["subtotal"]!);
        Assert.Equal(114m, (decimal)uncapped["discountAmount"]!);
        Assert.Equal(0m, (decimal)uncapped["deliveryFee"]!);
        Assert.Equal(646m, (decimal)uncapped["total"]!);

        // Free-shipping threshold (600, judged before any discount): 380 pays delivery, 760 does not.
        var belowThreshold = (await session.QuoteAsync(new[] { ("var-1-1", 1) }))["quote"]!;
        Assert.Equal(50m, (decimal)belowThreshold["deliveryFee"]!);
        Assert.Equal(220m, (decimal)belowThreshold["amountNeededForFreeDelivery"]!);
        Assert.Equal(430m, (decimal)belowThreshold["total"]!);

        var aboveThreshold = (await session.QuoteAsync(new[] { ("var-1-1", 2) }))["quote"]!;
        Assert.Equal(0m, (decimal)aboveThreshold["deliveryFee"]!);
        Assert.Equal(0m, (decimal)aboveThreshold["amountNeededForFreeDelivery"]!);
        Assert.Equal(760m, (decimal)aboveThreshold["total"]!);
    }

    [Fact]
    public async Task Placed_order_stores_the_capped_discount_and_counts_one_coupon_use()
    {
        var (session, _) = await NewLoggedInSessionAsync();
        var usageBefore = await CouponUsageAsync("WELCOME15");

        var order = await PlaceOrderForCapAsync(session);

        Assert.Equal(1140m, (decimal)order["subtotal"]!);
        Assert.Equal(150m, (decimal)order["discountAmount"]!);
        Assert.Equal("WELCOME15", order["discountCode"]!.GetValue<string>());
        Assert.Equal(0m, (decimal)order["deliveryFee"]!);
        Assert.Equal(990m, (decimal)order["total"]!);

        var orderId = order["id"]!.GetValue<string>();
        Assert.Equal(150m, await ScalarAsync<decimal>("SELECT DiscountAmount FROM Orders WHERE Id = @id", ("@id", orderId)));
        Assert.Equal(990m, await ScalarAsync<decimal>("SELECT Total FROM Orders WHERE Id = @id", ("@id", orderId)));
        Assert.Equal(usageBefore + 1, await CouponUsageAsync("WELCOME15"));
    }

    private async Task<System.Text.Json.Nodes.JsonNode> PlaceOrderForCapAsync(ApiSession session)
    {
        var items = new[] { ("var-1-1", 3) };
        var token = (await session.QuoteAsync(items, "WELCOME15"))["quoteToken"]!.GetValue<string>();
        var response = await session.PlaceOrderAsync(token, NewIdempotencyKey(), items, "WELCOME15");
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await ApiSession.ReadJsonAsync(response))["order"]!;
    }

    [Fact]
    public async Task Quote_reports_inapplicable_coupon_without_blocking_pricing()
    {
        var session = NewSession();

        var quote = await session.QuoteAsync(new[] { ("var-1-2", 1) }, "LUMA50");
        var body = quote["quote"]!;

        Assert.Equal(0m, (decimal)body["discountAmount"]!);
        Assert.Null(body["appliedDiscountCode"]);
        Assert.Equal(430m, (decimal)body["total"]!);
        Assert.Contains(
            body["issues"]!.AsArray(),
            issue => issue!["code"]!.GetValue<string>() == "CouponNotApplicable");
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("100")]
    public async Task Rejects_invalid_quantities_instead_of_clamping(string quantity)
    {
        var session = NewSession();
        await session.RefreshCsrfAsync();

        var response = await session.SendAsync(
            HttpMethod.Post,
            "/api/v1/checkout/quote",
            System.Text.Json.Nodes.JsonNode.Parse(
                $$"""{"items":[{"variantId":"var-1-2","quantity":{{quantity}}}]}"""));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await ApiSession.ReadJsonAsync(response);
        Assert.Equal("InvalidQuantity", body["errorCode"]!.GetValue<string>());
        Assert.Equal(
            "Quantity must be a whole number between 1 and 99.",
            body["errors"]!["items[0].quantity"]![0]!.GetValue<string>());

        // Rejected, not clamped: no priced quote and no token came back for a "corrected" quantity.
        Assert.Null(body["quote"]);
        Assert.Null(body["quoteToken"]);
    }
}
