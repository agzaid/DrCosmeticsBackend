using System.Net;
using System.Text.RegularExpressions;
using LumaBeauty.IntegrationTests.Infrastructure;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// The coupon pages. This class is also the reference for testing a module: arrange through the API or SQL, act through
/// the pages the way a browser does, and assert what the page shows and what the rest of the system now does.
/// </summary>
public sealed class AdminCouponTests : AdminAreaTestBase
{
    public AdminCouponTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private static string UniqueCode() => "MVC" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();

    private static string InDays(int days) => DateTime.UtcNow.AddDays(days).ToString("yyyy-MM-dd");

    private static object Form(
        string code,
        string type = "percentage",
        string value = "10",
        string min = "",
        string max = "",
        string? expiry = null,
        string uses = "",
        bool active = true) => new
        {
            Code = code,
            Type = type,
            Value = value,
            MinOrderAmount = min,
            MaxDiscount = max,
            ExpiryDate = expiry ?? InDays(30),
            UsageLimit = uses,
            Active = active ? "true" : "false"
        };

    private static Task<HttpResponseMessage> CreateAsync(AdminBrowser admin, object form) =>
        admin.PostFormAsync("/admin/coupons/create", form);

    private async Task<string> CreateCouponAsync(AdminBrowser admin, string? code = null, string uses = "", string value = "10")
    {
        code ??= UniqueCode();
        var response = await CreateAsync(admin, Form(code, value: value, uses: uses));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return code;
    }

    private Task<int> CouponCountAsync(string code) =>
        ScalarAsync<int>("SELECT COUNT(*) FROM DiscountCodes WHERE Code = @code", ("@code", code));

    private async Task<decimal> DiscountOfAsync(string code, string variantId)
    {
        var (buyer, _) = await NewLoggedInSessionAsync();
        var quote = (await buyer.QuoteAsync(new[] { (variantId, 1) }, code))["quote"]!;
        return (decimal)quote["discountAmount"]!;
    }

    [Fact]
    public async Task A_coupon_created_on_the_page_is_listed_and_really_discounts_an_order()
    {
        var admin = await NewAdminBrowserAsync();
        var code = UniqueCode();

        var response = await CreateAsync(admin, Form(code.ToLowerInvariant(), value: "20", min: "100", max: "50", uses: "5"));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/admin/coupons", AdminBrowser.RedirectTarget(response));
        var list = await admin.GetHtmlAsync("/admin/coupons");
        Assert.Contains($"Coupon {code} created.", list);
        Assert.Contains($"data-coupon=\"{code}\"", list);
        Assert.Contains("20% off", list);
        Assert.Contains("up to 50.00 EGP", list);

        // The page wrote what the storefront reads: 20% of 380 would be 76, the 50 EGP cap applies.
        var variantId = await NewVariantAsync(price: 380m);
        Assert.Equal(50m, await DiscountOfAsync(code, variantId));
    }

    [Fact]
    public async Task Wrong_values_are_shown_beside_their_fields_and_nothing_is_created()
    {
        var admin = await NewAdminBrowserAsync();
        var code = UniqueCode();

        var response = await CreateAsync(admin, Form(code, value: "150", min: "-5", expiry: InDays(-3), uses: "-1"));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        foreach (var (field, message) in new[]
                 {
                     ("Value", "Percentage cannot exceed 100"),
                     ("MinOrderAmount", "Minimum order amount cannot be negative"),
                     ("ExpiryDate", "Expiry date must be in the future"),
                     ("UsageLimit", "Usage limit cannot be negative")
                 })
        {
            Assert.True(
                Regex.IsMatch(html, $"data-valmsg-for=\"{field}\"[^>]*>\\s*{Regex.Escape(message)}"),
                $"expected '{message}' beside {field}");
        }

        // What the person typed stays in the form.
        Assert.Equal(code, AdminBrowser.FieldValue(html, "Code"));
        Assert.Equal("150", AdminBrowser.FieldValue(html, "Value"));
        Assert.Equal(0, await CouponCountAsync(code));
    }

    [Fact]
    public async Task A_missing_date_or_a_malformed_code_is_caught_before_any_handler_runs()
    {
        var admin = await NewAdminBrowserAsync();

        var response = await CreateAsync(admin, Form("not a code!", expiry: string.Empty));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Use letters, digits, dashes and underscores only.", html);
        Assert.Contains("Choose the last day the coupon works.", html);
    }

    [Fact]
    public async Task A_second_coupon_with_the_same_code_is_refused_on_the_code_field()
    {
        var admin = await NewAdminBrowserAsync();
        var code = await CreateCouponAsync(admin);

        var response = await CreateAsync(admin, Form(code.ToLowerInvariant()));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Matches($"data-valmsg-for=\"Code\"[^>]*>\\s*Coupon (?:'|&#x27;){code}(?:'|&#x27;) already exists", html);
        Assert.Equal(1, await CouponCountAsync(code));
    }

    [Fact]
    public async Task Editing_changes_the_terms_never_the_code_and_never_lets_the_limit_fall_below_the_uses_so_far()
    {
        var admin = await NewAdminBrowserAsync();
        var code = await CreateCouponAsync(admin, uses: "10");
        await ExecuteSqlAsync("UPDATE DiscountCodes SET CurrentUsage = 3 WHERE Code = @code", ("@code", code));

        var page = await admin.GetHtmlAsync($"/admin/coupons/edit/{code}");
        Assert.Equal("10", AdminBrowser.FieldValue(page, "Value")!.Split('.')[0]);
        Assert.Contains("readonly", Regex.Match(page, "<input[^>]*name=\"Code\"[^>]*>").Value);

        // A form that names another code still edits the coupon in the address.
        var saved = await admin.PostFormAsync(
            $"/admin/coupons/edit/{code}", Form("SOMETHINGELSE", value: "25", uses: "10"), tokenPage: $"/admin/coupons/edit/{code}");
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal(25m, await ScalarAsync<decimal>("SELECT Value FROM DiscountCodes WHERE Code = @code", ("@code", code)));
        Assert.Equal(0, await CouponCountAsync("SOMETHINGELSE"));

        // Three uses are on record, so a limit of two would contradict history.
        var refused = await admin.PostFormAsync(
            $"/admin/coupons/edit/{code}", Form(code, uses: "2"), tokenPage: $"/admin/coupons/edit/{code}");
        var html = await refused.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Contains("cannot be lower than the 3 time(s)", html);
        Assert.Equal(10, await ScalarAsync<int>("SELECT UsageLimit FROM DiscountCodes WHERE Code = @code", ("@code", code)));
    }

    [Fact]
    public async Task Switching_a_coupon_off_stops_it_working_and_switching_it_on_restores_it()
    {
        var admin = await NewAdminBrowserAsync();
        var code = await CreateCouponAsync(admin, value: "10");
        var variantId = await NewVariantAsync(price: 380m);
        Assert.Equal(38m, await DiscountOfAsync(code, variantId));

        var off = await admin.PostFormAsync($"/admin/coupons/deactivate/{code}", new { }, tokenPage: "/admin/coupons");
        Assert.Equal(HttpStatusCode.Redirect, off.StatusCode);
        var list = await admin.GetHtmlAsync("/admin/coupons");
        Assert.Contains($"Coupon {code} switched off.", list);
        Assert.Matches($"data-coupon=\"{code}\" data-state=\"Inactive\"", list);
        Assert.Equal(0m, await DiscountOfAsync(code, variantId));

        var on = await admin.PostFormAsync($"/admin/coupons/activate/{code}", new { }, tokenPage: "/admin/coupons");
        Assert.Equal(HttpStatusCode.Redirect, on.StatusCode);
        Assert.Equal(38m, await DiscountOfAsync(code, variantId));
    }

    [Fact]
    public async Task An_expired_coupon_cannot_be_switched_on_until_its_date_is_extended()
    {
        var admin = await NewAdminBrowserAsync();
        var code = await CreateCouponAsync(admin);
        await admin.PostFormAsync($"/admin/coupons/deactivate/{code}", new { }, tokenPage: "/admin/coupons");
        await ExecuteSqlAsync(
            "UPDATE DiscountCodes SET ExpiryDateUtc = DATEADD(day, -1, SYSUTCDATETIME()) WHERE Code = @code", ("@code", code));

        var on = await admin.PostFormAsync($"/admin/coupons/activate/{code}", new { }, tokenPage: "/admin/coupons");
        Assert.Equal(HttpStatusCode.Redirect, on.StatusCode);
        Assert.Contains("has expired", await admin.GetHtmlAsync("/admin/coupons"));
        Assert.False(await ScalarAsync<bool>("SELECT IsActive FROM DiscountCodes WHERE Code = @code", ("@code", code)));

        // Extending the date and saving it switched on is the way back.
        var saved = await admin.PostFormAsync(
            $"/admin/coupons/edit/{code}", Form(code, expiry: InDays(10)), tokenPage: $"/admin/coupons/edit/{code}");
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.True(await ScalarAsync<bool>("SELECT IsActive FROM DiscountCodes WHERE Code = @code", ("@code", code)));
    }

    [Fact]
    public async Task Uses_of_a_coupon_are_listed_on_its_page_with_the_orders_they_discounted()
    {
        var admin = await NewAdminBrowserAsync();
        var code = await CreateCouponAsync(admin, value: "10");
        var variantId = await NewVariantAsync(price: 380m);
        var order = await PlaceOrderAsync(new[] { (variantId, 1) }, coupon: code);

        var page = await admin.GetHtmlAsync($"/admin/coupons/edit/{code}");

        Assert.Contains(order.OrderNumber, page);
        Assert.Contains("38.00 EGP", page);
        Assert.Matches(@"<span class=""fw-semibold"">1</span> of unlimited uses", page);
    }

    [Fact]
    public async Task Lists_can_be_narrowed_by_state()
    {
        var admin = await NewAdminBrowserAsync();
        var live = await CreateCouponAsync(admin);
        var off = await CreateCouponAsync(admin);
        await admin.PostFormAsync($"/admin/coupons/deactivate/{off}", new { }, tokenPage: "/admin/coupons");

        var liveList = await admin.GetHtmlAsync("/admin/coupons?status=live");
        var offList = await admin.GetHtmlAsync("/admin/coupons?status=off");

        Assert.Contains($"data-coupon=\"{live}\"", liveList);
        Assert.DoesNotContain($"data-coupon=\"{off}\"", liveList);
        Assert.Contains($"data-coupon=\"{off}\"", offList);
        Assert.DoesNotContain($"data-coupon=\"{live}\"", offList);
    }

    [Fact]
    public async Task Only_a_post_changes_a_coupon_and_an_unknown_coupon_is_a_404_page()
    {
        var admin = await NewAdminBrowserAsync();
        var code = await CreateCouponAsync(admin);

        // A link, an image tag or a prefetch can issue a GET from any page: it must not be able to switch a coupon off.
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/admin/coupons/deactivate/{code}")).StatusCode);
        Assert.True(await ScalarAsync<bool>("SELECT IsActive FROM DiscountCodes WHERE Code = @code", ("@code", code)));

        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/admin/coupons/edit/NO-SUCH-COUPON")).StatusCode);
        var missing = await admin.PostFormAsync("/admin/coupons/activate/NO-SUCH-COUPON", new { }, tokenPage: "/admin/coupons");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task The_pages_are_free_of_inline_script_and_external_code()
    {
        var admin = await NewAdminBrowserAsync();
        var code = await CreateCouponAsync(admin);

        foreach (var path in new[] { "/admin/coupons", "/admin/coupons/create", $"/admin/coupons/edit/{code}" })
        {
            HtmlAssert.CspClean(await admin.GetHtmlAsync(path), path);
        }
    }
}
