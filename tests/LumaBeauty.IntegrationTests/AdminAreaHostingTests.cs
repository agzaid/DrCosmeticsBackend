using System.Net;
using System.Text.RegularExpressions;
using LumaBeauty.Infrastructure.Identity;
using LumaBeauty.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// The administration pages on the host as a deployment runs it (environment Staging: Secure cookies, the
/// Content-Security-Policy, the storefront build served from the web root). Development sends no policy, so only this
/// host can show that a page really works under it.
/// </summary>
public sealed class AdminAreaHostingTests : IClassFixture<StagingFactory>
{
    private const string Password = "Staging!Pass-123";

    private readonly StagingFactory _factory;

    public AdminAreaHostingTests(StagingFactory factory) => _factory = factory;

    private static readonly Uri Https = new("https://localhost");

    private static async Task<string> CreateAdminAsync(StagingFactory factory)
    {
        var email = $"admin-{Guid.NewGuid():N}@example.com";
        await using var scope = factory.Services.CreateAsyncScope();
        await AccountProvisioning.EnsureRolesAsync(scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>());
        var created = await AccountProvisioning.CreateAdministratorAsync(
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(), email, Password, "Staging Admin");
        Assert.True(created.Succeeded, string.Join("; ", created.Errors.Select(error => error.Description)));
        return email;
    }

    private async Task<AdminBrowser> SignedInAsync()
    {
        var browser = AdminBrowser.For(_factory, Https);
        await browser.SignInAsync(await CreateAdminAsync(_factory), Password);
        return browser;
    }

    [Fact]
    public async Task Pages_run_under_the_content_security_policy_and_every_asset_they_reference_is_served()
    {
        var browser = await SignedInAsync();
        var pages = new Dictionary<string, HttpResponseMessage>
        {
            ["/admin"] = await browser.GetAsync("/admin"),
            ["/admin/account/login"] = await AdminBrowser.For(_factory, Https).GetAsync("/admin/account/login")
        };

        foreach (var (path, response) in pages)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var policy = response.Headers.GetValues("Content-Security-Policy").Single();
            Assert.Contains("script-src 'self'", policy);
            Assert.DoesNotContain("'unsafe-inline'", policy.Split(';').Single(part => part.Trim().StartsWith("script-src")));

            var html = await response.Content.ReadAsStringAsync();
            HtmlAssert.CspClean(html, path);

            var assets = Regex.Matches(html, "(?:src|href)=\"(/admin-assets/[^\"]+)\"").Select(match => match.Groups[1].Value).ToList();
            Assert.Contains(assets, asset => asset.EndsWith("/js/admin.js"));
            foreach (var asset in assets)
            {
                var served = await browser.GetAsync(asset);
                Assert.True(served.StatusCode == HttpStatusCode.OK, $"{path} references {asset}, which answered {(int)served.StatusCode}.");
            }
        }
    }

    [Fact]
    public async Task The_storefront_shell_never_answers_for_an_admin_address()
    {
        var anonymous = AdminBrowser.For(_factory, Https);

        // /admin is the area: a visitor is sent to sign in, never handed the storefront.
        var admin = await anonymous.GetAsync("/admin");
        Assert.Equal(HttpStatusCode.Redirect, admin.StatusCode);
        Assert.StartsWith("/admin/account/login", AdminBrowser.RedirectTarget(admin));

        // An address below /admin that is no page is the area's 404 page, not a client route of the storefront.
        var missing = await anonymous.GetAsync("/admin/no/such/page");
        var missingHtml = await missing.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Contains("Page not found", missingHtml);
        Assert.DoesNotContain("<div id=\"root\">", missingHtml);

        // Everything else that is not a file is still the storefront's, including near misses of the prefix.
        foreach (var path in new[] { "/shop/some/client/route", "/administrator", "/admin-panel", "/adminx/products" })
        {
            var client = await anonymous.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, client.StatusCode);
            Assert.Contains("<div id=\"root\">", await client.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task Assets_are_served_without_signing_in_with_the_caching_their_names_allow()
    {
        var anonymous = AdminBrowser.For(_factory, Https);

        var own = await anonymous.GetAsync("/admin-assets/css/admin.css");
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        Assert.Equal("text/css", own.Content.Headers.ContentType!.MediaType);
        Assert.Equal("no-cache", own.Headers.CacheControl!.ToString());
        Assert.NotNull(own.Headers.ETag);
        Assert.False(own.Headers.Contains("Set-Cookie"));

        var vendored = await anonymous.GetAsync("/admin-assets/vendor/bootstrap-5.3.8/css/bootstrap.min.css");
        Assert.Equal(HttpStatusCode.OK, vendored.StatusCode);
        Assert.Equal(TimeSpan.FromDays(365), vendored.Headers.CacheControl!.MaxAge);
        Assert.Contains("immutable", vendored.Headers.CacheControl.ToString());

        var font = await anonymous.GetAsync("/admin-assets/vendor/bootstrap-icons-1.13.2/fonts/bootstrap-icons.woff2");
        Assert.Equal(HttpStatusCode.OK, font.StatusCode);
        Assert.Equal("font/woff2", font.Content.Headers.ContentType!.MediaType);

        // A file that does not exist is a plain 404, never the storefront shell served as a script or a style sheet.
        var gone = await anonymous.GetAsync("/admin-assets/js/missing.js");
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        Assert.DoesNotContain("<div id=\"root\">", await gone.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Cookies_of_the_area_are_secure_http_only_and_same_site_and_the_session_ends_with_the_browser()
    {
        var email = await CreateAdminAsync(_factory);
        var browser = AdminBrowser.For(_factory, Https);

        await browser.SignInAsync(email, Password);
        var session = browser.SetCookies.Last(cookie => cookie.StartsWith("luma_auth=", StringComparison.Ordinal));
        AssertCookieFlags(session);
        Assert.DoesNotContain("expires=", session, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("max-age=", session, StringComparison.OrdinalIgnoreCase);

        AssertCookieFlags(browser.SetCookies.First(cookie => cookie.StartsWith("luma_csrf=", StringComparison.Ordinal)));

        var logout = await browser.PostFormAsync("/admin/account/logout", new { }, tokenPage: "/admin");
        Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);
        AssertCookieFlags(browser.SetCookies.Last(cookie => cookie.StartsWith("luma_flash=", StringComparison.Ordinal)));

        var remembered = AdminBrowser.For(_factory, Https);
        var response = await remembered.PostFormAsync(
            "/admin/account/login",
            new { Email = email, Password, ReturnUrl = string.Empty, RememberMe = "true" });
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains(
            "expires=",
            remembered.SetCookies.Last(cookie => cookie.StartsWith("luma_auth=", StringComparison.Ordinal)),
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Too_many_sign_in_attempts_are_refused_with_the_area_error_page()
    {
        await using var limited = StagingFactory.With(new Dictionary<string, string?> { ["RateLimits:AuthPermitLimit"] = "3" });
        await ((IAsyncLifetime)limited).InitializeAsync();
        var email = await CreateAdminAsync(limited);
        var browser = AdminBrowser.For(limited, Https);

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            var wrong = await browser.PostFormAsync(
                "/admin/account/login", new { Email = email, Password = "wrong-password", ReturnUrl = string.Empty });
            Assert.Equal(HttpStatusCode.OK, wrong.StatusCode);
        }

        var refused = await browser.PostFormAsync(
            "/admin/account/login", new { Email = email, Password, ReturnUrl = string.Empty });

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal("text/html", refused.Content.Headers.ContentType!.MediaType);
        Assert.Contains("Too many attempts", await refused.Content.ReadAsStringAsync());
        Assert.NotNull(refused.Headers.RetryAfter);
    }

    [Fact]
    public async Task The_storefronts_cors_policy_covers_the_api_and_never_the_administration_pages()
    {
        await using var shared = StagingFactory.With(new Dictionary<string, string?> { ["Cors:AllowedOrigins:0"] = "https://shop.example" });
        await ((IAsyncLifetime)shared).InitializeAsync();
        var browser = AdminBrowser.For(shared, Https);

        async Task<HttpResponseMessage> AskFromTheStorefrontAsync(string path)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add("Origin", "https://shop.example");
            return await browser.Client.SendAsync(request);
        }

        var api = await AskFromTheStorefrontAsync("/api/v1/products?pageSize=1");
        Assert.Equal("https://shop.example", api.Headers.GetValues("Access-Control-Allow-Origin").Single());

        // A page that carries the antiforgery token must not be readable from another origin.
        var login = await AskFromTheStorefrontAsync("/admin/account/login");
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.False(login.Headers.Contains("Access-Control-Allow-Origin"));
        Assert.False(login.Headers.Contains("Access-Control-Allow-Credentials"));
    }

    private static void AssertCookieFlags(string setCookie)
    {
        Assert.Contains("secure", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", setCookie, StringComparison.OrdinalIgnoreCase);
    }
}
