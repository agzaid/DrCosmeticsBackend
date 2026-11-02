using System.Net;
using System.Text.Json.Nodes;

namespace LumaBeauty.IntegrationTests;

public sealed class OwnershipIntegrationTests : CustomerTestBase
{
    public OwnershipIntegrationTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private async Task<(string OrderId, ApiSession Session)> PlaceOrderForAsync()
    {
        var (session, _) = await NewLoggedInSessionAsync();
        var token = (await session.QuoteAsync(new[] { ("var-1-1", 1) }))["quoteToken"]!.GetValue<string>();
        var response = await session.PlaceOrderAsync(token, NewIdempotencyKey(), new[] { ("var-1-1", 1) });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var orderId = (await ApiSession.ReadJsonAsync(response))["order"]!["id"]!.GetValue<string>();
        return (orderId, session);
    }

    private static async Task AssertHiddenAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await ApiSession.ReadJsonAsync(response);
        Assert.Equal("NotFound", body["errorCode"]!.GetValue<string>());
        Assert.Null(body["order"]);
    }

    [Fact]
    public async Task Another_customer_cannot_read_the_order()
    {
        var (orderId, owner) = await PlaceOrderForAsync();
        var (other, _) = await NewLoggedInSessionAsync();

        await AssertHiddenAsync(await other.Client.GetAsync($"/api/v1/orders/{orderId}"));

        var ownerRead = await owner.Client.GetAsync($"/api/v1/orders/{orderId}");
        Assert.Equal(HttpStatusCode.OK, ownerRead.StatusCode);
        Assert.Equal(
            orderId,
            (await ApiSession.ReadJsonAsync(ownerRead))["order"]!["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task Visitor_without_login_or_guest_cookie_gets_404_for_an_order()
    {
        var (orderId, _) = await PlaceOrderForAsync();
        var visitor = NewSession();

        await AssertHiddenAsync(await visitor.Client.GetAsync($"/api/v1/orders/{orderId}"));
    }

    [Fact]
    public async Task Guest_order_is_readable_only_with_the_guest_cookie()
    {
        var guest = NewSession();
        await guest.CreateGuestSessionAsync();
        var token = (await guest.QuoteAsync(new[] { ("var-1-1", 1) }))["quoteToken"]!.GetValue<string>();
        var response = await guest.PlaceOrderAsync(token, NewIdempotencyKey(), new[] { ("var-1-1", 1) });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var placed = (await ApiSession.ReadJsonAsync(response))["order"]!;
        var orderId = placed["id"]!.GetValue<string>();

        var ownRead = await guest.Client.GetAsync($"/api/v1/orders/{orderId}");
        Assert.Equal(HttpStatusCode.OK, ownRead.StatusCode);
        Assert.Equal(placed.ToJsonString(), (await ApiSession.ReadJsonAsync(ownRead))["order"]!.ToJsonString());

        // The cookie-less visitor is indistinguishable from a non-owner: 404.
        await AssertHiddenAsync(await NewSession().Client.GetAsync($"/api/v1/orders/{orderId}"));
    }

    [Fact]
    public async Task Guest_order_is_hidden_from_another_guest_scope_and_from_signed_in_customers()
    {
        var guest = NewSession();
        await guest.CreateGuestSessionAsync();
        var order = await PlaceOrderOkAsync(guest, new[] { ("var-1-1", 1) });
        var orderId = order["id"]!.GetValue<string>();

        var otherGuest = NewSession();
        await otherGuest.CreateGuestSessionAsync();
        await AssertHiddenAsync(await otherGuest.Client.GetAsync($"/api/v1/orders/{orderId}"));

        var (customer, _) = await NewLoggedInSessionAsync();
        await AssertHiddenAsync(await customer.Client.GetAsync($"/api/v1/orders/{orderId}"));

        var ownRead = await guest.Client.GetAsync($"/api/v1/orders/{orderId}");
        Assert.Equal(HttpStatusCode.OK, ownRead.StatusCode);
    }

    [Fact]
    public async Task Checkout_attempt_recovery_requires_the_owning_scope()
    {
        var guest = NewSession();
        await guest.CreateGuestSessionAsync();
        var token = (await guest.QuoteAsync(new[] { ("var-1-1", 1) }))["quoteToken"]!.GetValue<string>();
        var key = NewIdempotencyKey();
        var placed = await guest.PlaceOrderAsync(token, key, new[] { ("var-1-1", 1) });
        Assert.Equal(HttpStatusCode.Created, placed.StatusCode);
        var orderId = (await ApiSession.ReadJsonAsync(placed))["order"]!["id"]!.GetValue<string>();

        var recovered = await guest.Client.GetAsync($"/api/v1/checkout/attempts/{key}");
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        var body = await ApiSession.ReadJsonAsync(recovered);
        Assert.True(body["isDuplicate"]!.GetValue<bool>());
        Assert.Equal(orderId, body["order"]!["id"]!.GetValue<string>());

        var otherGuest = NewSession();
        await otherGuest.CreateGuestSessionAsync();
        var (customer, _) = await NewLoggedInSessionAsync();
        foreach (var stranger in new[] { otherGuest, customer })
        {
            var denied = await stranger.Client.GetAsync($"/api/v1/checkout/attempts/{key}");
            Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
            Assert.Null((await ApiSession.ReadJsonAsync(denied))["order"]);
        }

        var visitor = await NewSession().Client.GetAsync($"/api/v1/checkout/attempts/{key}");
        Assert.Equal(HttpStatusCode.NotFound, visitor.StatusCode);
        Assert.Null((await ApiSession.ReadJsonAsync(visitor))["order"]);
    }

    [Fact]
    public async Task Addresses_are_owner_scoped()
    {
        var (owner, _) = await NewLoggedInSessionAsync();
        var (other, _) = await NewLoggedInSessionAsync();

        var create = await owner.SendAsync(
            HttpMethod.Post,
            "/api/v1/customer/addresses",
            new
            {
                fullName = "Owner Name",
                mobileNumber = "01012345678",
                governorate = "Cairo",
                city = "Nasr City",
                streetAddress = "12 El-Nasr Street",
                isDefault = true
            });

        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var created = await ApiSession.ReadJsonAsync(create);
        var addressId = created["addresses"]![0]!["id"]!.GetValue<string>();

        var deleteByOther = await other.SendAsync(
            HttpMethod.Delete, $"/api/v1/customer/addresses/{addressId}");
        Assert.Equal(HttpStatusCode.NotFound, deleteByOther.StatusCode);

        var listForOther = await other.Client.GetAsync("/api/v1/customer/addresses");
        Assert.Empty((await ApiSession.ReadJsonAsync(listForOther))["addresses"]!.AsArray());

        // The refused delete must not have removed or altered the owner's row.
        var listForOwner = await owner.Client.GetAsync("/api/v1/customer/addresses");
        var ownerAddresses = (await ApiSession.ReadJsonAsync(listForOwner))["addresses"]!.AsArray();
        var surviving = Assert.Single(ownerAddresses)!;
        Assert.Equal(addressId, surviving["id"]!.GetValue<string>());
        Assert.Equal("Owner Name", surviving["fullName"]!.GetValue<string>());

        var deleteByOwner = await owner.SendAsync(
            HttpMethod.Delete, $"/api/v1/customer/addresses/{addressId}");
        Assert.Equal(HttpStatusCode.OK, deleteByOwner.StatusCode);
        Assert.Empty((await ApiSession.ReadJsonAsync(deleteByOwner))["addresses"]!.AsArray());
    }

    [Fact]
    public async Task Wishlist_is_idempotent_and_owner_scoped()
    {
        var (owner, _) = await NewLoggedInSessionAsync();

        async Task<string[]> OwnerListAsync() =>
            (await ApiSession.ReadJsonAsync(await owner.Client.GetAsync("/api/v1/customer/wishlist")))
                ["productIds"]!.AsArray().Select(id => id!.GetValue<string>()).ToArray();

        var first = await owner.SendAsync(HttpMethod.Put, "/api/v1/customer/wishlist/prod-1");
        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(new[] { "prod-1" }, await OwnerListAsync());

        var second = await owner.SendAsync(HttpMethod.Put, "/api/v1/customer/wishlist/prod-1");
        Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);
        Assert.Equal(new[] { "prod-1" }, await OwnerListAsync());

        var remove = await owner.SendAsync(HttpMethod.Delete, "/api/v1/customer/wishlist/prod-1");
        Assert.Equal(HttpStatusCode.NoContent, remove.StatusCode);
        Assert.Empty(await OwnerListAsync());

        var removeAgain = await owner.SendAsync(HttpMethod.Delete, "/api/v1/customer/wishlist/prod-1");
        Assert.Equal(HttpStatusCode.NoContent, removeAgain.StatusCode);
        Assert.Empty(await OwnerListAsync());

        var (other, _) = await NewLoggedInSessionAsync();
        var otherList = await other.Client.GetAsync("/api/v1/customer/wishlist");
        Assert.Empty((await ApiSession.ReadJsonAsync(otherList))["productIds"]!.AsArray());
    }
}
