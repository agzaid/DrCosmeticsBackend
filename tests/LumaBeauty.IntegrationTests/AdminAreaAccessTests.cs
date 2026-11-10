using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using LumaBeauty.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// Who may open the server-rendered administration pages, how they get in and out, and what they see when something
/// goes wrong. Pages themselves are tested with the module that owns them.
/// </summary>
public sealed class AdminAreaAccessTests : AdminAreaTestBase
{
    public AdminAreaAccessTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task An_anonymous_visitor_is_sent_to_the_sign_in_page_and_returns_to_the_page_after_signing_in()
    {
        var (_, email, password) = await CreateUserAsync($"admin-{Guid.NewGuid():N}@example.com", admin: true);
        var browser = NewBrowser();

        var challenge = await browser.GetAsync("/admin");
        Assert.Equal(HttpStatusCode.Redirect, challenge.StatusCode);
        Assert.Equal("/admin/account/login?ReturnUrl=%2Fadmin", AdminBrowser.RedirectTarget(challenge));

        var form = await browser.GetHtmlAsync("/admin/account/login?ReturnUrl=%2Fadmin");
        Assert.Equal("/admin", AdminBrowser.FieldValue(form, "ReturnUrl"));

        var target = await browser.SignInAsync(email, password, returnUrl: "/admin");
        Assert.Equal("/admin", target);

        var dashboard = await browser.GetHtmlAsync("/admin");
        Assert.Contains("Dashboard", dashboard);
        Assert.Contains("data-metric=\"total-sales\"", dashboard);
    }

    [Fact]
    public async Task A_customer_is_sent_to_the_access_denied_page_and_stays_signed_in_to_the_store()
    {
        var (customer, _) = await NewLoggedInSessionAsync();

        var response = await customer.Client.GetAsync("/admin");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/admin/account/denied?ReturnUrl=%2Fadmin", AdminBrowser.RedirectTarget(response));

        var denied = await customer.Client.GetAsync("/admin/account/denied");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Contains("Access denied", await denied.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, (await customer.Client.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Fact]
    public async Task A_script_calling_an_admin_page_gets_the_status_instead_of_a_redirect_to_html()
    {
        var anonymous = NewBrowser();
        var request = new HttpRequestMessage(HttpMethod.Get, "/admin");
        request.Headers.Add("X-Requested-With", "XMLHttpRequest");
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.Client.SendAsync(request)).StatusCode);

        var (customer, _) = await NewLoggedInSessionAsync();
        var customerRequest = new HttpRequestMessage(HttpMethod.Get, "/admin");
        customerRequest.Headers.Add("X-Requested-With", "XMLHttpRequest");
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.Client.SendAsync(customerRequest)).StatusCode);
    }

    [Fact]
    public async Task The_json_api_keeps_answering_with_statuses_not_redirects()
    {
        var anonymous = NewSession();
        var response = await anonymous.Client.GetAsync("/api/v1/admin/metrics");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);

        var (customer, _) = await NewLoggedInSessionAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.Client.GetAsync("/api/v1/admin/metrics")).StatusCode);
    }

    [Fact]
    public async Task Signing_in_needs_the_admin_role_and_a_customer_is_told_the_credentials_are_wrong()
    {
        var (_, customerEmail, customerPassword) = await CreateUserAsync($"cust-{Guid.NewGuid():N}@example.com");
        var (_, adminEmail, _) = await CreateUserAsync($"admin-{Guid.NewGuid():N}@example.com", admin: true);

        foreach (var (email, password) in new[]
                 {
                     (customerEmail, customerPassword),
                     (adminEmail, "not-the-password"),
                     ("nobody@example.com", "anything-at-all")
                 })
        {
            var browser = NewBrowser();
            var response = await browser.PostFormAsync(
                "/admin/account/login", new { Email = email, Password = password, ReturnUrl = string.Empty });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var html = await response.Content.ReadAsStringAsync();
            Assert.Contains("Invalid email or password", html);
            Assert.DoesNotContain(password, html);
            Assert.Null(browser.CookieValue("luma_auth"));
            Assert.Equal(HttpStatusCode.Redirect, (await browser.GetAsync("/admin")).StatusCode);
        }
    }

    [Fact]
    public async Task The_sign_in_form_refuses_a_post_without_the_antiforgery_token()
    {
        var (_, email, password) = await CreateUserAsync($"admin-{Guid.NewGuid():N}@example.com", admin: true);
        var browser = NewBrowser();

        var response = await browser.Client.PostAsync(
            "/admin/account/login",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["Email"] = email, ["Password"] = password }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType!.MediaType);
        Assert.Contains("could not be verified", await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Redirect, (await browser.GetAsync("/admin")).StatusCode);
    }

    [Theory]
    [InlineData("https://evil.example/phish", "/admin")]
    [InlineData("//evil.example/phish", "/admin")]
    [InlineData("/api/v1/auth/me", "/admin")]
    [InlineData("/administrator", "/admin")]
    [InlineData("/admin/dashboard?x=1", "/admin/dashboard?x=1")]
    public async Task After_signing_in_only_an_address_inside_the_area_is_followed(string returnUrl, string expected)
    {
        var (_, email, password) = await CreateUserAsync($"admin-{Guid.NewGuid():N}@example.com", admin: true);

        var target = await NewBrowser().SignInAsync(email, password, returnUrl);

        Assert.Equal(expected, target);
    }

    [Fact]
    public async Task Signing_out_kills_every_copy_of_the_session()
    {
        var (_, email, password) = await CreateUserAsync($"admin-{Guid.NewGuid():N}@example.com", admin: true);
        var browser = NewBrowser();
        await browser.SignInAsync(email, password);
        var stolen = browser.CookieValue("luma_auth");
        Assert.False(string.IsNullOrEmpty(stolen));

        var logout = await browser.PostFormAsync("/admin/account/logout", new { }, tokenPage: "/admin");
        Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);
        Assert.Equal("/admin/account/login", AdminBrowser.RedirectTarget(logout));
        Assert.Equal(HttpStatusCode.Redirect, (await browser.GetAsync("/admin")).StatusCode);

        var thief = Fixture.CreateClient(new WebApplicationFactoryClientOptions
        {
            HandleCookies = false,
            AllowAutoRedirect = false
        });
        var request = new HttpRequestMessage(HttpMethod.Get, "/admin");
        request.Headers.Add("Cookie", $"luma_auth={stolen}");
        var replay = await thief.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, replay.StatusCode);
        Assert.StartsWith("/admin/account/login", AdminBrowser.RedirectTarget(replay));
    }

    [Fact]
    public async Task One_session_serves_the_storefront_api_and_the_admin_pages()
    {
        var (viaApi, _) = await NewLoggedInSessionAsync(admin: true);
        var page = await viaApi.Client.GetAsync("/admin");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);

        var viaPages = await NewAdminBrowserAsync();
        var me = await viaPages.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.Equal("admin", (await ApiSession.ReadJsonAsync(me))["user"]!["role"]!.GetValue<string>());
    }

    [Fact]
    public async Task Antiforgery_tokens_work_for_the_pages_and_the_api_alike()
    {
        var browser = await NewAdminBrowserAsync();

        // A token fetched for the single-page app is accepted by a page's POST (sent as the header scripts use)...
        var csrf = (await (await browser.GetAsync("/api/v1/auth/csrf")).Content.ReadFromJsonAsync<JsonNode>())!["token"]!
            .GetValue<string>();
        var signOut = new HttpRequestMessage(HttpMethod.Post, "/admin/account/logout");
        signOut.Headers.Add("X-XSRF-TOKEN", csrf);
        Assert.Equal(HttpStatusCode.Redirect, (await browser.Client.SendAsync(signOut)).StatusCode);

        // ...and the token a page's form carries is accepted by the API.
        var again = await NewAdminBrowserAsync();
        var formToken = await again.TokenAsync("/admin");
        var guest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/guest/session");
        guest.Headers.Add("X-XSRF-TOKEN", formToken);
        Assert.Equal(HttpStatusCode.OK, (await again.Client.SendAsync(guest)).StatusCode);
    }

    [Fact]
    public async Task Administration_pages_are_never_stored_by_a_browser_or_a_proxy()
    {
        var browser = await NewAdminBrowserAsync();

        foreach (var path in new[] { "/admin", "/admin/account/login", "/admin/does-not-exist" })
        {
            var response = await browser.GetAsync(path);
            Assert.True(
                response.Headers.CacheControl?.NoStore == true,
                $"{path} ({(int)response.StatusCode}) must say Cache-Control: no-store, but said '{response.Headers.CacheControl}'.");
        }
    }

    [Fact]
    public async Task An_unknown_page_gets_the_area_404_page()
    {
        var browser = await NewAdminBrowserAsync();

        var response = await browser.GetAsync("/admin/no-such-module/at/all");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType!.MediaType);
        Assert.Contains("Page not found", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_posted_field_called_Id_never_replaces_the_record_named_in_the_address()
    {
        var browser = await NewAdminBrowserAsync();

        // The 404 page is re-executed with the original form still attached; its own id must stay the status code.
        var missing = await browser.PostFormAsync(
            "/admin/no-such-module/at/all", new { Id = "hijack" }, tokenPage: "/admin");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Contains("Page not found", await missing.Content.ReadAsStringAsync());

        // An action that works on "the order in the address" works on that order, whatever else the form says.
        var named = await PlaceOrderAsync(new[] { (await NewVariantAsync(price: 100m, stock: 5), 1) });
        var other = await PlaceOrderAsync(new[] { (await NewVariantAsync(price: 100m, stock: 5), 1) });
        var response = await browser.PostFormAsync(
            $"/admin/orders/changestatus/{named.OrderId}",
            new { Id = other.OrderId, Status = "Confirmed" },
            tokenPage: $"/admin/orders/details/{named.OrderId}");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(
            "Confirmed", await ScalarAsync<string>("SELECT Status FROM Orders WHERE Id = @id", ("@id", named.OrderId)));
        Assert.Equal(
            "Pending", await ScalarAsync<string>("SELECT Status FROM Orders WHERE Id = @id", ("@id", other.OrderId)));
    }

    [Theory]
    [InlineData("/admin/faultingadmin/unhandled", 500, "Something went wrong")]
    [InlineData("/admin/faultingadmin/toolarge", 413, "The upload is too large")]
    [InlineData("/admin/faultingadmin/commitunknown", 503, "could not confirm whether this change was saved")]
    [InlineData("/admin/faultingadmin/stale", 409, "changed by someone else while you were editing it")]
    public async Task A_failing_page_renders_the_area_error_page_without_internal_detail(
        string path, int status, string expectedText)
    {
        await using var faulty = Fixture.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
                services.AddControllersWithViews().AddApplicationPart(typeof(FaultingAdminController).Assembly)));
        var (_, email, password) = await CreateUserAsync($"admin-{Guid.NewGuid():N}@example.com", admin: true);
        var browser = AdminBrowser.For(faulty);
        await browser.SignInAsync(email, password);

        var response = await browser.GetAsync(path);
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType!.MediaType);
        Assert.Contains(expectedText, html);
        Assert.Contains("Reference:", html);
        Assert.DoesNotContain("internal detail", html);
        Assert.DoesNotContain("InvalidOperationException", html);
        Assert.True(response.Headers.CacheControl?.NoStore == true);
    }

    [Fact]
    public async Task The_sign_in_form_gives_one_answer_to_every_failure_including_a_paused_account()
    {
        var (_, email, password) = await CreateUserAsync($"admin-{Guid.NewGuid():N}@example.com", admin: true);
        var browser = NewBrowser();

        // Five wrong passwords pause the account (the sign-in protection). The form must keep sounding exactly as it does
        // for an address that belongs to nobody: otherwise it tells a stranger which addresses are accounts.
        for (var attempt = 1; attempt <= 6; attempt++)
        {
            var wrong = await browser.PostFormAsync(
                "/admin/account/login", new { Email = email, Password = $"wrong-password-{attempt}", ReturnUrl = string.Empty });
            var html = await wrong.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.OK, wrong.StatusCode);
            Assert.Contains("Invalid email or password", html);
            Assert.DoesNotContain("Too many failed attempts", html);
        }

        // The account really is paused: the right password does not get in either, and says the same thing.
        var paused = await browser.PostFormAsync(
            "/admin/account/login", new { Email = email, Password = password, ReturnUrl = string.Empty });
        var pausedHtml = await paused.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, paused.StatusCode);
        Assert.Contains("Invalid email or password", pausedHtml);
        Assert.DoesNotContain("Too many failed attempts", pausedHtml);
        Assert.Equal(HttpStatusCode.Redirect, (await browser.GetAsync("/admin")).StatusCode);
    }

    [Theory]
    [InlineData("/admin/customers")]
    [InlineData("/admin/products")]
    [InlineData("/admin/stock")]
    [InlineData("/admin/stock/ledger")]
    [InlineData("/admin/orders")]
    [InlineData("/admin/scraper")]
    public async Task A_page_number_beyond_any_list_is_an_empty_page_not_an_error(string list)
    {
        var browser = await NewAdminBrowserAsync();

        // (page - 1) * page size overflows an int long before the database could answer for such a page.
        var html = await browser.GetHtmlAsync($"{list}?page=2000000000");

        Assert.DoesNotContain("Something went wrong", html);
    }

    [Fact]
    public async Task Every_page_of_the_area_is_free_of_inline_script_and_external_code()
    {
        var anonymous = NewBrowser();
        HtmlAssert.CspClean(await anonymous.GetHtmlAsync("/admin/account/login"), "the sign-in page");

        var browser = await NewAdminBrowserAsync();
        HtmlAssert.CspClean(await browser.GetHtmlAsync("/admin"), "the dashboard");

        var notFound = await browser.GetAsync("/admin/no-such-page");
        HtmlAssert.CspClean(await notFound.Content.ReadAsStringAsync(), "the 404 page");

        var (customer, _) = await NewLoggedInSessionAsync();
        var denied = await customer.Client.GetAsync("/admin/account/denied");
        HtmlAssert.CspClean(await denied.Content.ReadAsStringAsync(), "the access-denied page");
    }
}
