using System.Net;
using System.Text.Json.Nodes;

namespace LumaBeauty.IntegrationTests;

public sealed class AuthIntegrationTests : CustomerTestBase
{
    public AuthIntegrationTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task Wrong_password_returns_401_without_revealing_account_state()
    {
        var (_, email, _) = await CreateUserAsync($"wrong-{Guid.NewGuid():N}@example.com");
        var session = NewSession();
        await session.RefreshCsrfAsync();

        var response = await session.SendAsync(
            HttpMethod.Post, "/api/v1/auth/login", new { email, password = "NotThePassword1" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync();
        var body = System.Text.Json.Nodes.JsonNode.Parse(raw)!;
        Assert.Equal("NotAuthenticated", body["errorCode"]!.GetValue<string>());
        Assert.Equal("Invalid email or password", body["detail"]!.GetValue<string>());
        Assert.DoesNotContain(email, raw, StringComparison.OrdinalIgnoreCase);
        Assert.Null(body["errors"]);

        // A failed login must neither sign the caller in nor leave an auth cookie behind.
        Assert.DoesNotContain(
            session.SetCookieValues,
            cookie => cookie.StartsWith("luma_auth=", StringComparison.Ordinal)
                && !cookie.StartsWith("luma_auth=;", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.Unauthorized, (await session.Client.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Customer_is_forbidden_from_admin_endpoints()
    {
        var (customer, _) = await NewLoggedInSessionAsync();

        var response = await customer.Client.GetAsync("/api/v1/admin/products");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var body = await ApiSession.ReadJsonAsync(response);
        Assert.Equal("Forbidden", body["errorCode"]!.GetValue<string>());
    }

    [Fact]
    public async Task Anonymous_admin_request_is_unauthenticated()
    {
        var session = NewSession();

        var response = await session.Client.GetAsync("/api/v1/admin/products");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);

        // Written by middleware rather than an endpoint, but still the documented problem document.
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
        var body = await ApiSession.ReadJsonAsync(response);
        Assert.Equal("NotAuthenticated", body["errorCode"]!.GetValue<string>());
    }

    [Fact]
    public async Task Admin_can_read_admin_catalog()
    {
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);

        async Task<(int Total, JsonArray Products)> ReadAsync(string status)
        {
            var response = await admin.Client.GetAsync($"/api/v1/admin/products?status={status}&pageSize=60");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ApiSession.ReadJsonAsync(response);
            return (body["total"]!.GetValue<int>(), body["products"]!.AsArray());
        }

        var (allBefore, allProducts) = await ReadAsync("all");
        var (publishedBefore, publishedProducts) = await ReadAsync("published");
        var (archivedBefore, _) = await ReadAsync("archived");

        Assert.True(publishedBefore >= 22);
        Assert.Equal(allBefore, publishedBefore + archivedBefore);
        Assert.All(publishedProducts, item => Assert.Equal("published", item!["status"]!.GetValue<string>()));
        Assert.All(allProducts, item =>
        {
            var variants = item!["variants"]!.AsArray();
            Assert.NotEmpty(variants);
            Assert.All(variants, variant => Assert.True(variant!["stock"]!.GetValue<int>() >= 0));
        });

        // The admin view includes exactly what the public one hides: archive a fresh product and watch it move.
        var product = await CreateProductAsync(admin, stock: 7);
        var (allAfterCreate, listedAfterCreate) = await ReadAsync("all");
        Assert.Equal(allBefore + 1, allAfterCreate);
        var created = Assert.Single(listedAfterCreate, item => item!["id"]!.GetValue<string>() == product.ProductId)!;
        Assert.Equal("published", created["status"]!.GetValue<string>());
        Assert.Equal(7, created["variants"]![0]!["stock"]!.GetValue<int>());

        await admin.RefreshCsrfAsync();
        var archive = await admin.SendAsync(HttpMethod.Delete, $"/api/v1/admin/products/{product.ProductId}");
        Assert.Equal(HttpStatusCode.OK, archive.StatusCode);

        var (publishedAfter, publishedListed) = await ReadAsync("published");
        var (archivedAfter, archivedListed) = await ReadAsync("archived");
        var (allAfter, _) = await ReadAsync("all");
        Assert.Equal(publishedBefore, publishedAfter);
        Assert.Equal(archivedBefore + 1, archivedAfter);
        Assert.Equal(allBefore + 1, allAfter);
        Assert.DoesNotContain(publishedListed, item => item!["id"]!.GetValue<string>() == product.ProductId);
        var archivedEntry = Assert.Single(
            archivedListed, item => item!["id"]!.GetValue<string>() == product.ProductId)!;
        Assert.Equal("archived", archivedEntry["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task Public_registration_cannot_escalate_to_admin()
    {
        var session = NewSession();
        await session.RefreshCsrfAsync();
        var email = $"escalate-{Guid.NewGuid():N}@example.com";

        var response = await session.SendAsync(
            HttpMethod.Post,
            "/api/v1/auth/register",
            new
            {
                email,
                fullName = "Escalation Attempt",
                mobileNumber = "01012345678",
                password = "TestPass!123",
                role = "admin"
            });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await ApiSession.ReadJsonAsync(response);
        Assert.Equal("customer", body["user"]!["role"]!.GetValue<string>());

        var me = await session.Client.GetAsync("/api/v1/auth/me");
        var profile = await ApiSession.ReadJsonAsync(me);
        Assert.Equal("customer", profile["user"]!["role"]!.GetValue<string>());
    }

    [Fact]
    public async Task Unsafe_request_without_csrf_token_is_rejected()
    {
        var (session, _) = await NewLoggedInSessionAsync();

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/customer/addresses")
        {
            Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json")
        };

        var response = await session.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await ApiSession.ReadJsonAsync(response);
        Assert.Equal("CsrfVerificationFailed", body["errorCode"]!.GetValue<string>());
    }
}
