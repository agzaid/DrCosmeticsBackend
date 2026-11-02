using System.Net;
using System.Text.Json.Nodes;

namespace LumaBeauty.IntegrationTests;

/// <summary>A-29: wishlist PUT/DELETE are idempotent, never invert state, are owner-scoped and omit archived products.</summary>
public sealed class CustomerWishlistTests : CustomerTestBase
{
    public CustomerWishlistTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private static async Task<string[]> ListAsync(ApiSession session)
    {
        var response = await session.Client.GetAsync("/api/v1/customer/wishlist");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ApiSession.ReadJsonAsync(response))["productIds"]!.AsArray()
            .Select(id => id!.GetValue<string>())
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();
    }

    private static async Task<HttpStatusCode> PutAsync(ApiSession session, string productId) =>
        (await session.SendAsync(HttpMethod.Put, $"/api/v1/customer/wishlist/{productId}")).StatusCode;

    private static async Task<HttpStatusCode> DeleteAsync(ApiSession session, string productId) =>
        (await session.SendAsync(HttpMethod.Delete, $"/api/v1/customer/wishlist/{productId}")).StatusCode;

    [Fact]
    public async Task Repeated_put_and_delete_never_invert_the_list()
    {
        var (owner, _) = await NewLoggedInSessionAsync();
        Assert.Empty(await ListAsync(owner));

        Assert.Equal(HttpStatusCode.NoContent, await PutAsync(owner, "prod-1"));
        Assert.Equal(new[] { "prod-1" }, await ListAsync(owner));

        Assert.Equal(HttpStatusCode.NoContent, await PutAsync(owner, "prod-1"));
        Assert.Equal(new[] { "prod-1" }, await ListAsync(owner));

        Assert.Equal(HttpStatusCode.NoContent, await PutAsync(owner, "prod-2"));
        Assert.Equal(new[] { "prod-1", "prod-2" }, await ListAsync(owner));

        Assert.Equal(HttpStatusCode.NoContent, await DeleteAsync(owner, "prod-1"));
        Assert.Equal(new[] { "prod-2" }, await ListAsync(owner));

        Assert.Equal(HttpStatusCode.NoContent, await DeleteAsync(owner, "prod-1"));
        Assert.Equal(new[] { "prod-2" }, await ListAsync(owner));

        Assert.Equal(HttpStatusCode.NoContent, await PutAsync(owner, "prod-1"));
        Assert.Equal(new[] { "prod-1", "prod-2" }, await ListAsync(owner));
    }

    [Fact]
    public async Task Deleting_a_product_that_was_never_wishlisted_is_a_no_op()
    {
        var (owner, _) = await NewLoggedInSessionAsync();
        await PutAsync(owner, "prod-1");

        Assert.Equal(HttpStatusCode.NoContent, await DeleteAsync(owner, "prod-3"));
        Assert.Equal(new[] { "prod-1" }, await ListAsync(owner));
    }

    [Fact]
    public async Task Adding_an_unknown_product_is_not_found_and_changes_nothing()
    {
        var (owner, _) = await NewLoggedInSessionAsync();
        await PutAsync(owner, "prod-1");

        var response = await owner.SendAsync(HttpMethod.Put, "/api/v1/customer/wishlist/prod-does-not-exist");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("NotFound", await ErrorCodeOfAsync(response));
        Assert.Equal(new[] { "prod-1" }, await ListAsync(owner));
    }

    [Fact]
    public async Task Wishlists_are_per_user_and_another_users_delete_cannot_remove_the_entry()
    {
        var (owner, _) = await NewLoggedInSessionAsync();
        var (other, _) = await NewLoggedInSessionAsync();
        await PutAsync(owner, "prod-1");

        Assert.Empty(await ListAsync(other));
        Assert.Equal(HttpStatusCode.NoContent, await DeleteAsync(other, "prod-1"));
        Assert.Equal(new[] { "prod-1" }, await ListAsync(owner));

        // The same product on both lists is two independent entries.
        await PutAsync(other, "prod-1");
        await DeleteAsync(owner, "prod-1");
        Assert.Empty(await ListAsync(owner));
        Assert.Equal(new[] { "prod-1" }, await ListAsync(other));
    }

    [Fact]
    public async Task Archived_products_are_omitted_from_the_wishlist()
    {
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);
        var product = await CreateProductAsync(admin);
        var (owner, _) = await NewLoggedInSessionAsync();
        await PutAsync(owner, "prod-1");
        Assert.Equal(HttpStatusCode.NoContent, await PutAsync(owner, product.ProductId));
        Assert.Equal(
            new[] { "prod-1", product.ProductId }.OrderBy(id => id, StringComparer.Ordinal).ToArray(),
            await ListAsync(owner));

        await admin.RefreshCsrfAsync();
        var archive = await admin.SendAsync(HttpMethod.Delete, $"/api/v1/admin/products/{product.ProductId}");
        Assert.Equal(HttpStatusCode.OK, archive.StatusCode);

        Assert.Equal(new[] { "prod-1" }, await ListAsync(owner));
    }

    [Fact]
    public async Task Wishlist_requires_a_signed_in_customer()
    {
        var visitor = NewSession();
        await visitor.RefreshCsrfAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.Client.GetAsync("/api/v1/customer/wishlist")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await PutAsync(visitor, "prod-1"));
        Assert.Equal(HttpStatusCode.Unauthorized, await DeleteAsync(visitor, "prod-1"));
    }
}
