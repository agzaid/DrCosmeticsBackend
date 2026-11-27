using System.Net;
using System.Text.RegularExpressions;

namespace LumaBeauty.IntegrationTests;

public sealed class InvoiceTests : AdminTestBase
{
    public InvoiceTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task An_invoice_is_issued_once_keeps_its_number_and_is_visible_to_the_admin()
    {
        var first = await PlaceOrderAsync(new[] { ("var-1-1", 1) });
        var second = await PlaceOrderAsync(new[] { ("var-1-1", 1) });
        var admin = await NewAdminAsync();

        var issued = await IssueAsync(first.Buyer, first.OrderId);
        var number = issued["invoiceNumber"]!.GetValue<string>();
        Assert.Matches(new Regex(@"\AINV-\d{6}\z"), number);

        var again = await IssueAsync(first.Buyer, first.OrderId);
        Assert.Equal(number, again["invoiceNumber"]!.GetValue<string>());
        Assert.Equal(
            issued["invoiceIssuedAt"]!.GetValue<DateTime>(),
            again["invoiceIssuedAt"]!.GetValue<DateTime>());

        // Staff reading the same order get the stored number, and the next order gets the next number.
        var viaAdmin = await admin.SendAsync(HttpMethod.Post, $"/api/v1/admin/orders/{first.OrderId}/invoice");
        Assert.Equal(HttpStatusCode.OK, viaAdmin.StatusCode);
        Assert.Equal(number, (await ApiSession.ReadJsonAsync(viaAdmin))["order"]!["invoiceNumber"]!.GetValue<string>());

        var next = await admin.SendAsync(HttpMethod.Post, $"/api/v1/admin/orders/{second.OrderId}/invoice");
        var nextNumber = (await ApiSession.ReadJsonAsync(next))["order"]!["invoiceNumber"]!.GetValue<string>();
        Assert.Equal(
            int.Parse(number["INV-".Length..]) + 1,
            int.Parse(nextNumber["INV-".Length..]));

        // The number is stored: the admin list shows it and can search by it.
        var found = await admin.SendAsync(HttpMethod.Get, $"/api/v1/admin/orders?search={number}");
        var orders = (await ApiSession.ReadJsonAsync(found))["orders"]!.AsArray();
        var match = Assert.Single(orders);
        Assert.Equal(first.OrderId, match!["id"]!.GetValue<string>());
        Assert.Equal(number, match["invoiceNumber"]!.GetValue<string>());
    }

    [Fact]
    public async Task Someone_who_does_not_own_the_order_cannot_issue_or_learn_of_its_invoice()
    {
        var placed = await PlaceOrderAsync(new[] { ("var-1-1", 1) });
        var (stranger, _) = await NewLoggedInSessionAsync();

        var response = await stranger.SendAsync(HttpMethod.Post, $"/api/v1/orders/{placed.OrderId}/invoice");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        var admin = await NewAdminAsync();
        var list = await admin.SendAsync(HttpMethod.Get, "/api/v1/admin/orders?pageSize=100");
        var stored = (await ApiSession.ReadJsonAsync(list))["orders"]!.AsArray()
            .Single(order => order!["id"]!.GetValue<string>() == placed.OrderId);
        Assert.Null(stored!["invoiceNumber"]);
    }

    private static async Task<System.Text.Json.Nodes.JsonNode> IssueAsync(ApiSession session, string orderId)
    {
        await session.RefreshCsrfAsync();
        var response = await session.SendAsync(HttpMethod.Post, $"/api/v1/orders/{orderId}/invoice");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ApiSession.ReadJsonAsync(response))["order"]!;
    }
}
