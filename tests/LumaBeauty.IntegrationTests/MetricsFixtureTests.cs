using System.Net;
using System.Text.Json.Nodes;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// A-31. This class holds exactly one test so its database is pristine: the absolute fixture values are only
/// true before any other test touched orders, stock or products.
/// </summary>
public sealed class MetricsFixtureTests : AdminTestBase
{
    public MetricsFixtureTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task Metrics_match_the_fixture_exactly_and_follow_a_new_order_and_its_cancellation()
    {
        var admin = await NewAdminAsync();

        // 1. Pristine seeded database.
        var seeded = await MetricsAsync(admin);
        Assert.Equal(1559m, (decimal)seeded["totalSales"]!);
        Assert.Equal(3, seeded["totalOrders"]!.GetValue<int>());
        Assert.Equal(519.67m, (decimal)seeded["averageOrderValue"]!);
        Assert.Equal(1, seeded["lowStockCount"]!.GetValue<int>());
        Assert.Equal(22, seeded["totalProducts"]!.GetValue<int>());
        Assert.Equal(629m, (decimal)seeded["collectedRevenue"]!);

        var byStatus = seeded["ordersByStatus"]!.AsObject();
        Assert.Equal(
            new[] { "Cancelled", "Confirmed", "Delivered", "OutForDelivery", "Pending", "Shipped" },
            byStatus.Select(pair => pair.Key).OrderBy(key => key, StringComparer.Ordinal).ToArray());
        Assert.Equal(1, byStatus["Pending"]!.GetValue<int>());
        Assert.Equal(0, byStatus["Confirmed"]!.GetValue<int>());
        Assert.Equal(1, byStatus["Shipped"]!.GetValue<int>());
        Assert.Equal(0, byStatus["OutForDelivery"]!.GetValue<int>());
        Assert.Equal(1, byStatus["Delivered"]!.GetValue<int>());
        Assert.Equal(0, byStatus["Cancelled"]!.GetValue<int>());

        // Out-of-stock variant var-1-4 (stock 0) is not "low stock"; var-3-3 (stock 5) is.
        var lowStock = Assert.Single(seeded["lowStockItems"]!.AsArray())!;
        Assert.Equal("prod-3", lowStock["productId"]!.GetValue<string>());
        Assert.Equal("Petal Touch Liquid Blush", lowStock["productName"]!["en"]!.GetValue<string>());
        Assert.Equal("بلاش سائل بتلات الورد", lowStock["productName"]!["ar"]!.GetValue<string>());
        Assert.Equal("VEL-BLS-03", lowStock["variantSku"]!.GetValue<string>());
        Assert.Equal("Berry Haze", lowStock["shadeName"]!["en"]!.GetValue<string>());
        Assert.Equal("15ml", lowStock["size"]!.GetValue<string>());
        Assert.Equal(5, lowStock["stock"]!.GetValue<int>());

        // 2. One new Pending order for 1 x var-1-1 (380 + 50 delivery = 430).
        var placed = await PlaceOrderAsync(new[] { ("var-1-1", 1) });
        Assert.Equal(430m, placed.Total);

        var afterOrder = await MetricsAsync(admin);
        Assert.Equal(1989m, (decimal)afterOrder["totalSales"]!);
        Assert.Equal(4, afterOrder["totalOrders"]!.GetValue<int>());
        Assert.Equal(497.25m, (decimal)afterOrder["averageOrderValue"]!);
        Assert.Equal(2, afterOrder["ordersByStatus"]!["Pending"]!.GetValue<int>());
        Assert.Equal(629m, (decimal)afterOrder["collectedRevenue"]!);
        Assert.Equal(1, afterOrder["lowStockCount"]!.GetValue<int>());

        // 3. Cancelling excludes the order from sales and the average but keeps it in the order count.
        await placed.Buyer.RefreshCsrfAsync();
        var cancelled = await placed.Buyer.SendAsync(HttpMethod.Post, $"/api/v1/orders/{placed.OrderId}/cancel");
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);

        var afterCancel = await MetricsAsync(admin);
        Assert.Equal(1559m, (decimal)afterCancel["totalSales"]!);
        Assert.Equal(4, afterCancel["totalOrders"]!.GetValue<int>());
        Assert.Equal(519.67m, (decimal)afterCancel["averageOrderValue"]!);
        Assert.Equal(1, afterCancel["ordersByStatus"]!["Pending"]!.GetValue<int>());
        Assert.Equal(1, afterCancel["ordersByStatus"]!["Cancelled"]!.GetValue<int>());
        Assert.Equal(629m, (decimal)afterCancel["collectedRevenue"]!);
    }
}
