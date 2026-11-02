using System.Net;
using System.Text.Json.Nodes;

namespace LumaBeauty.IntegrationTests;

/// <summary>A-26: GET /customer/orders returns only the caller's orders, paged, newest first; guest orders are absent.</summary>
public sealed class CustomerOrderHistoryTests : CustomerTestBase
{
    public CustomerOrderHistoryTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private static async Task<JsonNode> ListAsync(ApiSession session, string query = "")
    {
        var response = await session.Client.GetAsync($"/api/v1/customer/orders{query}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ApiSession.ReadJsonAsync(response);
    }

    private static string[] IdsOf(JsonNode page) =>
        page["orders"]!.AsArray().Select(order => order!["id"]!.GetValue<string>()).ToArray();

    [Fact]
    public async Task History_contains_only_the_callers_orders_across_customers_guests_and_legacy_data()
    {
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);
        var product = await CreateProductAsync(admin, price: 100m, stock: 30);
        var items = new[] { (product.VariantId, 1) };

        var (me, _) = await NewLoggedInSessionAsync();
        var (someoneElse, _) = await NewLoggedInSessionAsync();
        var guest = NewSession();
        await guest.CreateGuestSessionAsync();

        var mine = (await PlaceOrderOkAsync(me, items))["id"]!.GetValue<string>();
        var theirs = (await PlaceOrderOkAsync(someoneElse, items))["id"]!.GetValue<string>();
        var guestOrder = (await PlaceOrderOkAsync(guest, items))["id"]!.GetValue<string>();

        var page = await ListAsync(me);

        Assert.Equal(new[] { mine }, IdsOf(page));
        Assert.Equal(1, page["total"]!.GetValue<int>());
        Assert.DoesNotContain(theirs, IdsOf(page));
        Assert.DoesNotContain(guestOrder, IdsOf(page));
        Assert.DoesNotContain("ord-1001", IdsOf(page));
        Assert.DoesNotContain("ord-1793405636807-335295", IdsOf(page));

        // The listed order carries the same snapshot the placement returned.
        Assert.Equal(100m, (decimal)page["orders"]![0]!["items"]![0]!["unitPrice"]!);
    }

    [Fact]
    public async Task History_is_paged_newest_first_without_gaps_or_duplicates()
    {
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);
        var product = await CreateProductAsync(admin, price: 100m, stock: 30);
        var items = new[] { (product.VariantId, 1) };
        var (me, _) = await NewLoggedInSessionAsync();

        var placedOldestFirst = new List<string>();
        for (var index = 0; index < 5; index++)
        {
            placedOldestFirst.Add((await PlaceOrderOkAsync(me, items))["id"]!.GetValue<string>());
        }

        var expectedNewestFirst = placedOldestFirst.AsEnumerable().Reverse().ToArray();

        var first = await ListAsync(me, "?page=1&pageSize=2");
        var second = await ListAsync(me, "?page=2&pageSize=2");
        var third = await ListAsync(me, "?page=3&pageSize=2");
        var beyond = await ListAsync(me, "?page=4&pageSize=2");

        foreach (var page in new[] { first, second, third, beyond })
        {
            Assert.Equal(2, page["pageSize"]!.GetValue<int>());
            Assert.Equal(5, page["total"]!.GetValue<int>());
            Assert.Equal(3, page["totalPages"]!.GetValue<int>());
        }

        Assert.Equal(1, first["page"]!.GetValue<int>());
        Assert.Equal(expectedNewestFirst[..2], IdsOf(first));
        Assert.Equal(expectedNewestFirst[2..4], IdsOf(second));
        Assert.Equal(expectedNewestFirst[4..], IdsOf(third));
        Assert.Equal(4, beyond["page"]!.GetValue<int>());
        Assert.Empty(IdsOf(beyond));
    }

    [Fact]
    public async Task History_of_a_customer_without_orders_is_an_empty_page()
    {
        var (me, _) = await NewLoggedInSessionAsync();

        var page = await ListAsync(me);

        Assert.Empty(IdsOf(page));
        Assert.Equal(0, page["total"]!.GetValue<int>());
        Assert.Equal(0, page["totalPages"]!.GetValue<int>());
        Assert.Equal(1, page["page"]!.GetValue<int>());
    }

    [Theory]
    [InlineData("?page=0")]
    [InlineData("?page=-1")]
    [InlineData("?pageSize=0")]
    [InlineData("?pageSize=-5")]
    [InlineData("?pageSize=101")]
    [InlineData("?page=1&pageSize=1000")]
    public async Task Out_of_range_paging_is_rejected(string query)
    {
        var (me, _) = await NewLoggedInSessionAsync();

        var response = await me.Client.GetAsync($"/api/v1/customer/orders{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("InvalidPaging", await ErrorCodeOfAsync(response));
    }

    [Fact]
    public async Task History_requires_a_signed_in_customer_a_guest_cookie_is_not_enough()
    {
        var guest = NewSession();
        await guest.CreateGuestSessionAsync();
        var orderId = (await PlaceOrderOkAsync(guest, new[] { ("var-1-1", 1) }))["id"]!.GetValue<string>();

        var anonymous = await NewSession().Client.GetAsync("/api/v1/customer/orders");
        var withGuestCookie = await guest.Client.GetAsync("/api/v1/customer/orders");

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, withGuestCookie.StatusCode);
        Assert.Equal("NotAuthenticated", await ErrorCodeOfAsync(withGuestCookie));
        Assert.DoesNotContain(orderId, await withGuestCookie.Content.ReadAsStringAsync());
    }
}
