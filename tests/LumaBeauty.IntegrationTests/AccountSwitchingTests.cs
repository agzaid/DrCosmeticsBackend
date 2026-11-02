using System.Net;
using System.Text.Json.Nodes;

namespace LumaBeauty.IntegrationTests;

/// <summary>A-25 / XC-3 / RF-4: user A logs out and user B logs in on the SAME client (one cookie jar).</summary>
public sealed class AccountSwitchingTests : CustomerTestBase
{
    public AccountSwitchingTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private sealed record Account(string Email, string Password);

    private async Task<Account> NewAccountAsync(string prefix)
    {
        var email = $"{prefix}-{Guid.NewGuid():N}@example.com";
        var (_, _, password) = await CreateUserAsync(email);
        return new Account(email, password);
    }

    private static object Address(string label) => new
    {
        label,
        fullName = "Account Owner",
        mobileNumber = "01012345678",
        governorate = "Cairo",
        city = "Nasr City",
        streetAddress = "12 El-Nasr Street, Apt 4"
    };

    private static async Task LogoutAsync(ApiSession session)
    {
        var response = await session.SendAsync(HttpMethod.Post, "/api/v1/auth/logout");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static string? LastIssuedAuthCookie(ApiSession session) =>
        session.SetCookieValues
            .Where(cookie => cookie.StartsWith("luma_auth=", StringComparison.Ordinal)
                && !cookie.StartsWith("luma_auth=;", StringComparison.Ordinal))
            .Select(cookie => cookie.Split(';')[0]["luma_auth=".Length..])
            .LastOrDefault();

    [Fact]
    public async Task Second_user_on_the_same_client_never_sees_the_first_users_data()
    {
        var accountA = await NewAccountAsync("owner-a");
        var accountB = await NewAccountAsync("owner-b");
        var session = NewSession();

        await session.LoginAsync(accountA.Email, accountA.Password);
        var orderId = (await PlaceOrderOkAsync(session, new[] { ("var-1-1", 1) }))["id"]!.GetValue<string>();
        await session.RefreshCsrfAsync();
        Assert.Equal(
            HttpStatusCode.Created,
            (await session.SendAsync(HttpMethod.Post, "/api/v1/customer/addresses", Address("A-home"))).StatusCode);
        Assert.Equal(
            HttpStatusCode.NoContent,
            (await session.SendAsync(HttpMethod.Put, "/api/v1/customer/wishlist/prod-1")).StatusCode);

        var ownOrders = await ApiSession.ReadJsonAsync(await session.Client.GetAsync("/api/v1/customer/orders"));
        Assert.Equal(1, ownOrders["total"]!.GetValue<int>());

        await LogoutAsync(session);
        await session.LoginAsync(accountB.Email, accountB.Password);

        var orders = await ApiSession.ReadJsonAsync(await session.Client.GetAsync("/api/v1/customer/orders"));
        Assert.Equal(0, orders["total"]!.GetValue<int>());
        Assert.Empty(orders["orders"]!.AsArray());

        var addresses = await ApiSession.ReadJsonAsync(await session.Client.GetAsync("/api/v1/customer/addresses"));
        Assert.Empty(addresses["addresses"]!.AsArray());

        var wishlist = await ApiSession.ReadJsonAsync(await session.Client.GetAsync("/api/v1/customer/wishlist"));
        Assert.Empty(wishlist["productIds"]!.AsArray());

        var me = await ApiSession.ReadJsonAsync(await session.Client.GetAsync("/api/v1/auth/me"));
        Assert.Equal(accountB.Email, me["user"]!["email"]!.GetValue<string>());
        Assert.Empty(me["user"]!["addresses"]!.AsArray());
        Assert.Empty(me["user"]!["wishlist"]!.AsArray());

        var foreignOrder = await session.Client.GetAsync($"/api/v1/orders/{orderId}");
        Assert.Equal(HttpStatusCode.NotFound, foreignOrder.StatusCode);

        // A's data was not lost by the switch: a fresh client signing in as A still sees it.
        var returning = NewSession();
        await returning.LoginAsync(accountA.Email, accountA.Password);
        var returningOrders = await ApiSession.ReadJsonAsync(await returning.Client.GetAsync("/api/v1/customer/orders"));
        Assert.Equal(1, returningOrders["total"]!.GetValue<int>());
        Assert.Equal(orderId, returningOrders["orders"]![0]!["id"]!.GetValue<string>());
        var returningAddresses = await ApiSession.ReadJsonAsync(await returning.Client.GetAsync("/api/v1/customer/addresses"));
        Assert.Equal("A-home", returningAddresses["addresses"]![0]!["label"]!.GetValue<string>());
        var returningWishlist = await ApiSession.ReadJsonAsync(await returning.Client.GetAsync("/api/v1/customer/wishlist"));
        Assert.Equal("prod-1", returningWishlist["productIds"]![0]!.GetValue<string>());
    }

    [Fact]
    public async Task Csrf_token_captured_before_login_is_rejected_afterwards_while_a_fresh_one_works()
    {
        var account = await NewAccountAsync("csrf-login");
        var session = NewSession();
        await session.RefreshCsrfAsync();
        var anonymousToken = session.Csrf;

        await session.LoginAsync(account.Email, account.Password);

        var stale = await SendWithCsrfAsync(
            session, HttpMethod.Post, "/api/v1/customer/addresses", anonymousToken, Address("stale"));
        Assert.Equal(HttpStatusCode.BadRequest, stale.StatusCode);
        Assert.Equal("CsrfVerificationFailed", await ErrorCodeOfAsync(stale));
        Assert.NotEqual(anonymousToken, session.Csrf);

        var fresh = await session.SendAsync(HttpMethod.Post, "/api/v1/customer/addresses", Address("fresh"));
        Assert.Equal(HttpStatusCode.Created, fresh.StatusCode);
        var addresses = (await ApiSession.ReadJsonAsync(fresh))["addresses"]!.AsArray();
        Assert.Single(addresses);
        Assert.Equal("fresh", addresses[0]!["label"]!.GetValue<string>());
    }

    [Fact]
    public async Task Csrf_token_of_the_logged_out_user_is_rejected_for_the_next_login_and_for_the_next_user()
    {
        var accountA = await NewAccountAsync("csrf-a");
        var accountB = await NewAccountAsync("csrf-b");
        var session = NewSession();
        await session.LoginAsync(accountA.Email, accountA.Password);
        var tokenOfA = session.Csrf;

        await LogoutAsync(session);

        // Anonymous again: A's token no longer matches the (now anonymous) identity, so even login needs a fresh one.
        var staleLogin = await SendWithCsrfAsync(
            session, HttpMethod.Post, "/api/v1/auth/login", tokenOfA,
            new { email = accountB.Email, password = accountB.Password });
        Assert.Equal(HttpStatusCode.BadRequest, staleLogin.StatusCode);
        Assert.Equal("CsrfVerificationFailed", await ErrorCodeOfAsync(staleLogin));

        await session.LoginAsync(accountB.Email, accountB.Password);

        // B is signed in; A's token is bound to A and must not authorise anything for B.
        var staleForB = await SendWithCsrfAsync(
            session, HttpMethod.Post, "/api/v1/customer/addresses", tokenOfA, Address("from-stale-token"));
        Assert.Equal(HttpStatusCode.BadRequest, staleForB.StatusCode);
        Assert.Equal("CsrfVerificationFailed", await ErrorCodeOfAsync(staleForB));
        Assert.NotEqual(tokenOfA, session.Csrf);

        var addresses = await ApiSession.ReadJsonAsync(await session.Client.GetAsync("/api/v1/customer/addresses"));
        Assert.Empty(addresses["addresses"]!.AsArray());

        var fresh = await session.SendAsync(HttpMethod.Post, "/api/v1/customer/addresses", Address("B-home"));
        Assert.Equal(HttpStatusCode.Created, fresh.StatusCode);
    }

    [Fact]
    public async Task Logout_clears_the_auth_cookie_and_ends_the_session()
    {
        var account = await NewAccountAsync("logout");
        var session = NewSession();
        await session.LoginAsync(account.Email, account.Password);
        Assert.NotNull(LastIssuedAuthCookie(session));
        Assert.Equal(
            HttpStatusCode.OK, (await session.Client.GetAsync("/api/v1/auth/me")).StatusCode);

        var cookiesBeforeLogout = session.SetCookieValues.Count;
        await LogoutAsync(session);

        var logoutCookies = session.SetCookieValues.Skip(cookiesBeforeLogout).ToList();
        var cleared = Assert.Single(logoutCookies, cookie => cookie.StartsWith("luma_auth=", StringComparison.Ordinal));
        Assert.StartsWith("luma_auth=;", cleared);
        Assert.Contains("1970", cleared);

        var me = await session.Client.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
        Assert.Equal("NotAuthenticated", await ErrorCodeOfAsync(me));
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await session.Client.GetAsync("/api/v1/customer/orders")).StatusCode);
    }

    [Fact]
    public async Task Replaying_the_old_auth_cookie_after_logout_does_not_authenticate()
    {
        var account = await NewAccountAsync("replay-cookie");
        var session = NewSession();
        await session.LoginAsync(account.Email, account.Password);
        var oldCookie = LastIssuedAuthCookie(session);
        Assert.NotNull(oldCookie);

        using var cookieless = NewCookielessClient();
        var request = () =>
        {
            var message = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me");
            message.Headers.TryAddWithoutValidation("Cookie", $"luma_auth={oldCookie}");
            return message;
        };
        Assert.Equal(HttpStatusCode.OK, (await cookieless.SendAsync(request())).StatusCode);

        await LogoutAsync(session);

        var afterLogout = await cookieless.SendAsync(request());
        Assert.Equal(HttpStatusCode.Unauthorized, afterLogout.StatusCode);
    }
}
