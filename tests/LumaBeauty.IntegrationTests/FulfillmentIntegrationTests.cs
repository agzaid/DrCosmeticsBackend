using System.Net;
using System.Text.Json.Nodes;

namespace LumaBeauty.IntegrationTests;

public sealed class FulfillmentIntegrationTests : AdminTestBase
{
    public FulfillmentIntegrationTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    /// <summary>
    /// Asserts the owner's view of the order: fulfilment status, history, and that no payment was recorded.
    /// </summary>
    private async Task<JsonNode> AssertUnpaidAsync(PlacedOrder placed, string status, params string[] history)
    {
        var order = await ReadOrderAsync(placed.Buyer, placed.OrderId);
        Assert.Equal(status, order["status"]!.GetValue<string>());
        Assert.Equal("Unpaid", order["paymentStatus"]!.GetValue<string>());
        Assert.Null(order["paymentCollectedAmount"]);
        Assert.Null(order["paymentCollectedAt"]);
        Assert.Equal(history, StatusHistoryOf(order));
        return order;
    }

    private async Task DriveToAsync(ApiSession admin, PlacedOrder placed, string status)
    {
        var path = status switch
        {
            "Pending" => Array.Empty<string>(),
            "Confirmed" => new[] { "Confirmed" },
            "Shipped" => new[] { "Confirmed", "Shipped" },
            "OutForDelivery" => new[] { "Confirmed", "Shipped", "OutForDelivery" },
            "Delivered" => new[] { "Confirmed", "Shipped", "OutForDelivery", "Delivered" },
            "Cancelled" => new[] { "Cancelled" },
            _ => throw new ArgumentOutOfRangeException(nameof(status), status, null)
        };

        foreach (var step in path)
        {
            var response = await PatchStatusAsync(admin, placed.OrderId, step);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    [Fact]
    public async Task Cancel_restores_stock_exactly_once_and_keeps_coupon_usage()
    {
        var usageBefore = await CouponUsageAsync("WELCOME15");
        var items = new[] { ("var-1-1", 1) };
        var stockBefore = await StockOfAsync("var-1-1");

        var placed = await PlaceOrderAsync(items, "WELCOME15");

        Assert.Equal(stockBefore - 1, await StockOfAsync("var-1-1"));
        Assert.Equal(usageBefore + 1, await CouponUsageAsync("WELCOME15"));

        await placed.Buyer.RefreshCsrfAsync();
        var cancelled = await placed.Buyer.SendAsync(
            HttpMethod.Post, $"/api/v1/orders/{placed.OrderId}/cancel");

        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        var body = await ApiSession.ReadJsonAsync(cancelled);
        Assert.Equal("Cancelled", body["order"]!["status"]!.GetValue<string>());
        Assert.True(body["order"]!["stockRestored"]!.GetValue<bool>());
        Assert.Equal(stockBefore, await StockOfAsync("var-1-1"));
        Assert.Equal(usageBefore + 1, await CouponUsageAsync("WELCOME15"));

        var second = await placed.Buyer.SendAsync(
            HttpMethod.Post, $"/api/v1/orders/{placed.OrderId}/cancel");

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        var secondBody = await ApiSession.ReadJsonAsync(second);
        Assert.Equal("InvalidOrderTransition", secondBody["errorCode"]!.GetValue<string>());
        Assert.Equal(stockBefore, await StockOfAsync("var-1-1"));
    }

    [Fact]
    public async Task Customer_cannot_cancel_another_customers_order()
    {
        var stockBefore = await StockOfAsync("var-1-1");
        var placed = await PlaceOrderAsync(new[] { ("var-1-1", 1) });
        var stockAfterOrder = await StockOfAsync("var-1-1");
        Assert.Equal(stockBefore - 1, stockAfterOrder);

        var (other, _) = await NewLoggedInSessionAsync();
        await other.RefreshCsrfAsync();

        var response = await other.SendAsync(HttpMethod.Post, $"/api/v1/orders/{placed.OrderId}/cancel");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("NotFound", ErrorCodeOf(await ApiSession.ReadJsonAsync(response)));

        // The attempt changed nothing: still Pending, stock still deducted, no restock recorded.
        var order = await AssertUnpaidAsync(placed, "Pending", "Pending");
        Assert.False(order["stockRestored"]!.GetValue<bool>());
        Assert.Equal(stockAfterOrder, await StockOfAsync("var-1-1"));
        Assert.Equal(
            0,
            await ScalarAsync<int>(
                "SELECT COUNT(*) FROM InventoryAdjustments WHERE OrderId = @id AND Delta > 0",
                ("@id", placed.OrderId)));
    }

    [Fact]
    public async Task Shipped_order_cannot_be_cancelled()
    {
        var placed = await PlaceOrderAsync(new[] { ("var-1-1", 1) });
        var admin = await NewAdminAsync();
        await DriveToAsync(admin, placed, "Shipped");

        var stockAfterShip = await StockOfAsync("var-1-1");
        await placed.Buyer.RefreshCsrfAsync();
        var cancelled = await placed.Buyer.SendAsync(
            HttpMethod.Post, $"/api/v1/orders/{placed.OrderId}/cancel");

        Assert.Equal(HttpStatusCode.Conflict, cancelled.StatusCode);
        var body = await ApiSession.ReadJsonAsync(cancelled);
        Assert.Equal("InvalidOrderTransition", body["errorCode"]!.GetValue<string>());
        Assert.Equal(stockAfterShip, await StockOfAsync("var-1-1"));
        await AssertUnpaidAsync(placed, "Shipped", "Pending", "Confirmed", "Shipped");
    }

    // ------------------------------------------------------------------ A-36

    [Fact]
    public async Task Admin_status_transitions_follow_the_frozen_matrix()
    {
        var stockBefore = await StockOfAsync("var-1-1");
        var placed = await PlaceOrderAsync(new[] { ("var-1-1", 1) });
        var stockAfterOrder = await StockOfAsync("var-1-1");
        var admin = await NewAdminAsync();
        await AssertUnpaidAsync(placed, "Pending", "Pending");

        // Pending -> Delivered skips three steps.
        var illegal = await PatchStatusAsync(admin, placed.OrderId, "Delivered");
        Assert.Equal(HttpStatusCode.Conflict, illegal.StatusCode);
        var illegalBody = await ApiSession.ReadJsonAsync(illegal);
        Assert.Equal("InvalidOrderTransition", ErrorCodeOf(illegalBody));
        Assert.Equal("Pending", illegalBody["context"]!["from"]!.GetValue<string>());
        Assert.Equal("Delivered", illegalBody["context"]!["to"]!.GetValue<string>());
        await AssertUnpaidAsync(placed, "Pending", "Pending");

        // Legal chain: every response and every read-back carries the new status and still-Unpaid payment.
        var expectedHistory = new List<string> { "Pending" };
        foreach (var status in new[] { "Confirmed", "Shipped", "OutForDelivery", "Delivered" })
        {
            var response = await PatchStatusAsync(admin, placed.OrderId, status, note: $"to {status}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var body = (await ApiSession.ReadJsonAsync(response))["order"]!;
            Assert.Equal(status, body["status"]!.GetValue<string>());
            Assert.Equal("Unpaid", body["paymentStatus"]!.GetValue<string>());

            expectedHistory.Add(status);
            var stored = await AssertUnpaidAsync(placed, status, expectedHistory.ToArray());
            Assert.Equal($"to {status}", stored["statusHistory"]!.AsArray().Last()!["note"]!.GetValue<string>());
        }

        // Delivered is terminal.
        foreach (var target in new[] { "Cancelled", "Shipped", "Confirmed", "Pending" })
        {
            var rejected = await PatchStatusAsync(admin, placed.OrderId, target);
            Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
            Assert.Equal("InvalidOrderTransition", ErrorCodeOf(await ApiSession.ReadJsonAsync(rejected)));
        }

        var final = await AssertUnpaidAsync(
            placed, "Delivered", "Pending", "Confirmed", "Shipped", "OutForDelivery", "Delivered");
        Assert.False(final["stockRestored"]!.GetValue<bool>());
        Assert.Equal(stockAfterOrder, await StockOfAsync("var-1-1"));
        Assert.Equal(stockBefore - 1, stockAfterOrder);
    }

    // Expected forbidden targets per current status, written out from DECISIONS D-STATUS (never derived from code).
    [Theory]
    [InlineData("Pending", new[] { "Shipped", "OutForDelivery", "Delivered" })]
    [InlineData("Confirmed", new[] { "Pending", "OutForDelivery", "Delivered" })]
    [InlineData("Shipped", new[] { "Pending", "Confirmed", "Cancelled", "Delivered" })]
    [InlineData("OutForDelivery", new[] { "Pending", "Confirmed", "Shipped", "Cancelled" })]
    [InlineData("Delivered", new[] { "Pending", "Confirmed", "Shipped", "OutForDelivery", "Cancelled" })]
    [InlineData("Cancelled", new[] { "Pending", "Confirmed", "Shipped", "OutForDelivery", "Delivered" })]
    public async Task Illegal_transitions_are_rejected_and_leave_status_payment_history_and_stock_untouched(
        string from, string[] forbiddenTargets)
    {
        var variantId = await NewVariantAsync();
        var placed = await PlaceOrderAsync(new[] { (variantId, 1) });
        var admin = await NewAdminAsync();
        await DriveToAsync(admin, placed, from);

        var historyBefore = StatusHistoryOf(await ReadOrderAsync(placed.Buyer, placed.OrderId));
        var stockBefore = await StockOfAsync(variantId);

        foreach (var target in forbiddenTargets)
        {
            var response = await PatchStatusAsync(admin, placed.OrderId, target);

            Assert.True(
                HttpStatusCode.Conflict == response.StatusCode,
                $"{from} -> {target} returned {(int)response.StatusCode}, expected 409.");
            Assert.Equal("InvalidOrderTransition", ErrorCodeOf(await ApiSession.ReadJsonAsync(response)));

            await AssertUnpaidAsync(placed, from, historyBefore);
            Assert.Equal(stockBefore, await StockOfAsync(variantId));
        }
    }

    [Fact]
    public async Task Admin_cancellation_restores_stock_once_and_blocks_further_transitions()
    {
        var stockBefore = await StockOfAsync("var-1-3");
        var placed = await PlaceOrderAsync(new[] { ("var-1-3", 2) });
        Assert.Equal(stockBefore - 2, await StockOfAsync("var-1-3"));
        var admin = await NewAdminAsync();
        await DriveToAsync(admin, placed, "Confirmed");

        var cancel = await PatchStatusAsync(admin, placed.OrderId, "Cancelled", "customer asked");

        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        var body = (await ApiSession.ReadJsonAsync(cancel))["order"]!;
        Assert.Equal("Cancelled", body["status"]!.GetValue<string>());
        Assert.True(body["stockRestored"]!.GetValue<bool>());
        Assert.Equal(stockBefore, await StockOfAsync("var-1-3"));

        // Un-cancel is not allowed and a second cancel does not restock again.
        Assert.Equal(HttpStatusCode.Conflict, (await PatchStatusAsync(admin, placed.OrderId, "Confirmed")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await PatchStatusAsync(admin, placed.OrderId, "Pending")).StatusCode);
        Assert.Equal(stockBefore, await StockOfAsync("var-1-3"));
        await AssertUnpaidAsync(placed, "Cancelled", "Pending", "Confirmed", "Cancelled");
    }

    [Fact]
    public async Task Unknown_status_value_and_unknown_order_are_rejected_without_changes()
    {
        var placed = await PlaceOrderAsync(new[] { (await NewVariantAsync(), 1) });
        var admin = await NewAdminAsync();

        var unknownStatus = await PatchStatusAsync(admin, placed.OrderId, "Teleported");
        Assert.Equal(HttpStatusCode.BadRequest, unknownStatus.StatusCode);
        var body = await ApiSession.ReadJsonAsync(unknownStatus);
        Assert.Equal("ValidationFailed", ErrorCodeOf(body));
        Assert.NotNull(body["errors"]!["status"]);
        await AssertUnpaidAsync(placed, "Pending", "Pending");

        var unknownOrder = await PatchStatusAsync(admin, "ord-does-not-exist", "Confirmed");
        Assert.Equal(HttpStatusCode.NotFound, unknownOrder.StatusCode);
    }

    // ------------------------------------------------------------------ A-37

    [Fact]
    public async Task Collection_is_refused_before_shipment_and_for_cancelled_orders()
    {
        var admin = await NewAdminAsync();

        var pending = await PlaceOrderAsync(new[] { (await NewVariantAsync(), 1) });
        var tooEarly = await CollectAsync(admin, pending.OrderId, pending.Total);
        Assert.Equal(HttpStatusCode.Conflict, tooEarly.StatusCode);
        Assert.Equal("PaymentNotEligible", ErrorCodeOf(await ApiSession.ReadJsonAsync(tooEarly)));
        await AssertUnpaidAsync(pending, "Pending", "Pending");

        await DriveToAsync(admin, pending, "Confirmed");
        var confirmed = await CollectAsync(admin, pending.OrderId, pending.Total);
        Assert.Equal(HttpStatusCode.Conflict, confirmed.StatusCode);
        Assert.Equal("PaymentNotEligible", ErrorCodeOf(await ApiSession.ReadJsonAsync(confirmed)));
        await AssertUnpaidAsync(pending, "Confirmed", "Pending", "Confirmed");

        var cancelled = await PlaceOrderAsync(new[] { (await NewVariantAsync(), 1) });
        await DriveToAsync(admin, cancelled, "Cancelled");
        var afterCancel = await CollectAsync(admin, cancelled.OrderId, cancelled.Total);
        Assert.Equal(HttpStatusCode.Conflict, afterCancel.StatusCode);
        Assert.Equal("PaymentNotEligible", ErrorCodeOf(await ApiSession.ReadJsonAsync(afterCancel)));
        await AssertUnpaidAsync(cancelled, "Cancelled", "Pending", "Cancelled");
    }

    [Fact]
    public async Task Collection_requires_the_exact_total_and_replays_safely()
    {
        var placed = await PlaceOrderAsync(new[] { ("var-1-1", 1) });
        var admin = await NewAdminAsync();
        await DriveToAsync(admin, placed, "Shipped");

        foreach (var wrong in new[] { placed.Total - 1m, placed.Total + 1m })
        {
            var rejected = await CollectAsync(admin, placed.OrderId, wrong);
            Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
            Assert.Equal("PaymentConflict", ErrorCodeOf(await ApiSession.ReadJsonAsync(rejected)));
            await AssertUnpaidAsync(placed, "Shipped", "Pending", "Confirmed", "Shipped");
        }

        var collected = await admin.SendAsync(
            HttpMethod.Post,
            $"/api/v1/admin/orders/{placed.OrderId}/payment/collect",
            new { amount = placed.Total, note = "cash received" });
        Assert.Equal(HttpStatusCode.OK, collected.StatusCode);
        var collectedBody = (await ApiSession.ReadJsonAsync(collected))["order"]!;
        Assert.Equal("Collected", collectedBody["paymentStatus"]!.GetValue<string>());
        Assert.Equal(placed.Total, (decimal)collectedBody["paymentCollectedAmount"]!);

        // Collection records payment only: fulfilment status and history are untouched.
        var stored = await ReadOrderAsync(placed.Buyer, placed.OrderId);
        Assert.Equal("Shipped", stored["status"]!.GetValue<string>());
        Assert.Equal("Collected", stored["paymentStatus"]!.GetValue<string>());
        Assert.Equal(placed.Total, (decimal)stored["paymentCollectedAmount"]!);
        Assert.NotNull(stored["paymentCollectedAt"]);
        Assert.Equal(new[] { "Pending", "Confirmed", "Shipped" }, StatusHistoryOf(stored));
        var collectedAt = stored["paymentCollectedAt"]!.GetValue<string>();

        // Same amount again: 200 and the original record, not a second collection.
        var replay = await CollectAsync(admin, placed.OrderId, placed.Total);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var replayed = await ReadOrderAsync(placed.Buyer, placed.OrderId);
        Assert.Equal(collectedAt, replayed["paymentCollectedAt"]!.GetValue<string>());
        Assert.Equal(placed.Total, (decimal)replayed["paymentCollectedAmount"]!);

        // Different amount after collection: 409 and the record is unchanged.
        var mismatch = await CollectAsync(admin, placed.OrderId, placed.Total - 1m);
        Assert.Equal(HttpStatusCode.Conflict, mismatch.StatusCode);
        Assert.Equal("PaymentConflict", ErrorCodeOf(await ApiSession.ReadJsonAsync(mismatch)));
        Assert.Equal(
            placed.Total,
            (decimal)(await ReadOrderAsync(placed.Buyer, placed.OrderId))["paymentCollectedAmount"]!);

        // Collection then cancel -> 409 and nothing is restocked.
        var stockBeforeCancel = await StockOfAsync("var-1-1");
        await placed.Buyer.RefreshCsrfAsync();
        var cancel = await placed.Buyer.SendAsync(HttpMethod.Post, $"/api/v1/orders/{placed.OrderId}/cancel");
        Assert.Equal(HttpStatusCode.Conflict, cancel.StatusCode);
        Assert.Equal("PaymentCollectedCannotCancel", ErrorCodeOf(await ApiSession.ReadJsonAsync(cancel)));
        Assert.Equal(stockBeforeCancel, await StockOfAsync("var-1-1"));

        var afterCancelAttempt = await ReadOrderAsync(placed.Buyer, placed.OrderId);
        Assert.Equal("Shipped", afterCancelAttempt["status"]!.GetValue<string>());
        Assert.Equal("Collected", afterCancelAttempt["paymentStatus"]!.GetValue<string>());
        Assert.False(afterCancelAttempt["stockRestored"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Collection_after_delivery_is_allowed_and_no_cancel_route_remains()
    {
        var variantId = await NewVariantAsync();
        var placed = await PlaceOrderAsync(new[] { (variantId, 1) });
        var admin = await NewAdminAsync();
        await DriveToAsync(admin, placed, "Delivered");

        var collected = await CollectAsync(admin, placed.OrderId, placed.Total);
        Assert.Equal(HttpStatusCode.OK, collected.StatusCode);

        var stored = await ReadOrderAsync(placed.Buyer, placed.OrderId);
        Assert.Equal("Delivered", stored["status"]!.GetValue<string>());
        Assert.Equal("Collected", stored["paymentStatus"]!.GetValue<string>());

        var stockBefore = await StockOfAsync(variantId);
        await placed.Buyer.RefreshCsrfAsync();
        var customerCancel = await placed.Buyer.SendAsync(HttpMethod.Post, $"/api/v1/orders/{placed.OrderId}/cancel");
        Assert.Equal(HttpStatusCode.Conflict, customerCancel.StatusCode);
        Assert.Equal("PaymentCollectedCannotCancel", ErrorCodeOf(await ApiSession.ReadJsonAsync(customerCancel)));

        var adminCancel = await PatchStatusAsync(admin, placed.OrderId, "Cancelled");
        Assert.Equal(HttpStatusCode.Conflict, adminCancel.StatusCode);
        Assert.Equal(stockBefore, await StockOfAsync(variantId));
        Assert.Equal("Delivered", (await ReadOrderAsync(placed.Buyer, placed.OrderId))["status"]!.GetValue<string>());
    }

    // ------------------------------------------------------------------ A-31 (relative deltas)

    [Fact]
    public async Task Metrics_reflect_stored_orders_and_collections()
    {
        var admin = await NewAdminAsync();

        var before = await MetricsAsync(admin);
        var ordersBefore = before["totalOrders"]!.GetValue<int>();
        var salesBefore = (decimal)before["totalSales"]!;
        var pendingBefore = before["ordersByStatus"]!["Pending"]!.GetValue<int>();
        var shippedBefore = before["ordersByStatus"]!["Shipped"]!.GetValue<int>();
        var cancelledBefore = before["ordersByStatus"]!["Cancelled"]!.GetValue<int>();
        var collectedBefore = (decimal)before["collectedRevenue"]!;

        var placed = await PlaceOrderAsync(new[] { (await NewVariantAsync(), 1) });

        var afterOrder = await MetricsAsync(admin);
        Assert.Equal(ordersBefore + 1, afterOrder["totalOrders"]!.GetValue<int>());
        Assert.Equal(salesBefore + placed.Total, (decimal)afterOrder["totalSales"]!);
        Assert.Equal(pendingBefore + 1, afterOrder["ordersByStatus"]!["Pending"]!.GetValue<int>());
        Assert.Equal(collectedBefore, (decimal)afterOrder["collectedRevenue"]!);

        // Shipping moves the status bucket but neither sales nor collected revenue.
        await DriveToAsync(admin, placed, "Shipped");
        var afterShip = await MetricsAsync(admin);
        Assert.Equal(pendingBefore, afterShip["ordersByStatus"]!["Pending"]!.GetValue<int>());
        Assert.Equal(shippedBefore + 1, afterShip["ordersByStatus"]!["Shipped"]!.GetValue<int>());
        Assert.Equal(salesBefore + placed.Total, (decimal)afterShip["totalSales"]!);
        Assert.Equal(collectedBefore, (decimal)afterShip["collectedRevenue"]!);

        var collect = await CollectAsync(admin, placed.OrderId, placed.Total);
        Assert.Equal(HttpStatusCode.OK, collect.StatusCode);
        var afterCollect = await MetricsAsync(admin);
        Assert.Equal(collectedBefore + placed.Total, (decimal)afterCollect["collectedRevenue"]!);
        Assert.Equal(salesBefore + placed.Total, (decimal)afterCollect["totalSales"]!);

        // The trailing cancel is refused and must not disturb any metric.
        await placed.Buyer.RefreshCsrfAsync();
        var cancel = await placed.Buyer.SendAsync(HttpMethod.Post, $"/api/v1/orders/{placed.OrderId}/cancel");
        Assert.Equal(HttpStatusCode.Conflict, cancel.StatusCode);
        Assert.Equal("PaymentCollectedCannotCancel", ErrorCodeOf(await ApiSession.ReadJsonAsync(cancel)));

        var final = await MetricsAsync(admin);
        Assert.Equal(ordersBefore + 1, final["totalOrders"]!.GetValue<int>());
        Assert.Equal(salesBefore + placed.Total, (decimal)final["totalSales"]!);
        Assert.Equal(collectedBefore + placed.Total, (decimal)final["collectedRevenue"]!);
        Assert.Equal(shippedBefore + 1, final["ordersByStatus"]!["Shipped"]!.GetValue<int>());
        Assert.Equal(cancelledBefore, final["ordersByStatus"]!["Cancelled"]!.GetValue<int>());
    }

    [Fact]
    public async Task Cancelled_orders_leave_sales_but_stay_in_the_order_count()
    {
        var admin = await NewAdminAsync();
        var before = await MetricsAsync(admin);
        var ordersBefore = before["totalOrders"]!.GetValue<int>();
        var salesBefore = (decimal)before["totalSales"]!;
        var cancelledBefore = before["ordersByStatus"]!["Cancelled"]!.GetValue<int>();

        var placed = await PlaceOrderAsync(new[] { (await NewVariantAsync(), 1) });
        await placed.Buyer.RefreshCsrfAsync();
        var cancel = await placed.Buyer.SendAsync(HttpMethod.Post, $"/api/v1/orders/{placed.OrderId}/cancel");
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);

        var after = await MetricsAsync(admin);
        Assert.Equal(ordersBefore + 1, after["totalOrders"]!.GetValue<int>());
        Assert.Equal(salesBefore, (decimal)after["totalSales"]!);
        Assert.Equal(cancelledBefore + 1, after["ordersByStatus"]!["Cancelled"]!.GetValue<int>());
    }

    [Fact]
    public async Task Admin_order_search_filters_by_status_and_order_number()
    {
        var admin = await NewAdminAsync();
        var pending = await PlaceOrderAsync(new[] { (await NewVariantAsync(), 1) });
        var confirmed = await PlaceOrderAsync(new[] { (await NewVariantAsync(), 1) });
        await DriveToAsync(admin, confirmed, "Confirmed");

        async Task<(JsonNode[] Orders, int Total)> ListAsync(string query)
        {
            var response = await admin.Client.GetAsync($"/api/v1/admin/orders?{query}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ApiSession.ReadJsonAsync(response);
            return (body["orders"]!.AsArray().Select(order => order!).ToArray(), body["total"]!.GetValue<int>());
        }

        static bool Contains(JsonNode[] orders, string id) =>
            orders.Any(order => order["id"]!.GetValue<string>() == id);

        // Both new orders are present in the unfiltered list.
        var all = await ListAsync("page=1&pageSize=100");
        Assert.True(Contains(all.Orders, pending.OrderId));
        Assert.True(Contains(all.Orders, confirmed.OrderId));

        // Order-number search: exact and case-insensitive partial both find exactly that order.
        var exact = await ListAsync($"search={Uri.EscapeDataString(pending.OrderNumber)}");
        Assert.Equal(1, exact.Total);
        Assert.Equal(pending.OrderId, Assert.Single(exact.Orders)["id"]!.GetValue<string>());

        var lowered = await ListAsync($"search={Uri.EscapeDataString(pending.OrderNumber.ToLowerInvariant())}");
        Assert.True(Contains(lowered.Orders, pending.OrderId));
        Assert.False(Contains(lowered.Orders, confirmed.OrderId));

        var none = await ListAsync("search=NO-SUCH-ORDER-ZZZ");
        Assert.Equal(0, none.Total);
        Assert.Empty(none.Orders);

        // Status filter: non-empty, homogeneous, and each order is in exactly its own bucket.
        var pendingList = await ListAsync("status=Pending&pageSize=100");
        Assert.NotEmpty(pendingList.Orders);
        Assert.All(pendingList.Orders, order => Assert.Equal("Pending", order["status"]!.GetValue<string>()));
        Assert.True(Contains(pendingList.Orders, pending.OrderId));
        Assert.False(Contains(pendingList.Orders, confirmed.OrderId));

        var confirmedList = await ListAsync("status=Confirmed&pageSize=100");
        Assert.NotEmpty(confirmedList.Orders);
        Assert.All(confirmedList.Orders, order => Assert.Equal("Confirmed", order["status"]!.GetValue<string>()));
        Assert.True(Contains(confirmedList.Orders, confirmed.OrderId));
        Assert.False(Contains(confirmedList.Orders, pending.OrderId));

        Assert.Equal(pendingList.Orders.Length, pendingList.Total);

        var invalidPage = await admin.Client.GetAsync("/api/v1/admin/orders?pageSize=500");
        Assert.Equal(HttpStatusCode.BadRequest, invalidPage.StatusCode);
        Assert.Equal("InvalidPaging", ErrorCodeOf(await ApiSession.ReadJsonAsync(invalidPage)));
    }

    [Fact]
    public async Task Customer_cannot_use_admin_order_endpoints()
    {
        var (customer, _) = await NewLoggedInSessionAsync();
        await customer.RefreshCsrfAsync();

        Assert.Equal(HttpStatusCode.Forbidden, (await customer.Client.GetAsync("/api/v1/admin/orders")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.Client.GetAsync("/api/v1/admin/metrics")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await customer.SendAsync(HttpMethod.Post, "/api/v1/admin/orders/ord-1001/payment/collect", new { })).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await customer.SendAsync(
                HttpMethod.Patch, "/api/v1/admin/orders/ord-1002/status", new { status = "Delivered" })).StatusCode);

        // The forbidden status change really did nothing to the seeded legacy order.
        Assert.Equal("Shipped", await ScalarAsync<string>("SELECT CAST(Status AS nvarchar(20)) FROM Orders WHERE Id = 'ord-1002'"));
    }
}
