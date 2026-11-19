using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LumaBeauty.IntegrationTests.Infrastructure;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// The new-order page: entering an order for a customer who phoned or came in. The form is posted as a browser would
/// post it and the small JSON endpoints the page script uses are called as the script does; what is asserted is the
/// page that comes back and what the rest of the system (database, stock, the customer's own account) now says.
/// The handlers behind it (pricing, stock, coupons, idempotency) have their own tests in AdminOrderEntryTests.
/// </summary>
public sealed class AdminOrderEntryPageTests : AdminAreaTestBase
{
    private const string NewPath = "/admin/orders/new";
    private const string CreatePath = "/admin/orders/create";
    private const string PreviewPath = "/admin/orders/preview";

    public AdminOrderEntryPageTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private static string Egp(decimal amount) => amount.ToString("N2", CultureInfo.InvariantCulture) + " EGP";

    private static string Decoded(string html) => WebUtility.HtmlDecode(html);

    private static string NewSubmissionId() => Guid.NewGuid().ToString("N");

    private static List<KeyValuePair<string, string>> Entry(
        string submissionId,
        (string VariantId, int Quantity)[] lines,
        string? customerId = null,
        string? coupon = null,
        bool waive = false,
        string? note = null,
        string fullName = "Mona Samir",
        string mobile = "01112345678",
        string street = "12 El-Nasr Street")
    {
        var fields = new List<KeyValuePair<string, string>>
        {
            new("SubmissionId", submissionId),
            new("CustomerId", customerId ?? string.Empty),
            new("FullName", fullName),
            new("MobileNumber", mobile),
            new("Governorate", "Cairo"),
            new("City", "Nasr City"),
            new("StreetAddress", street),
            new("BuildingApt", "Apt 4"),
            new("DeliveryNotes", "Call first"),
            new("DiscountCode", coupon ?? string.Empty),
            new("WaiveDeliveryFee", waive ? "true" : "false"),
            new("Note", note ?? string.Empty)
        };

        for (var index = 0; index < lines.Length; index++)
        {
            fields.Add(new($"Lines[{index}].VariantId", lines[index].VariantId));
            fields.Add(new($"Lines[{index}].Quantity", lines[index].Quantity.ToString(CultureInfo.InvariantCulture)));
        }

        return fields;
    }

    private static Task<HttpResponseMessage> CreateAsync(AdminBrowser admin, List<KeyValuePair<string, string>> fields) =>
        admin.PostFormAsync(CreatePath, fields, tokenPage: NewPath);

    /// <summary>Asserts the post redirected to the new order's page, and returns the order's id with that page.</summary>
    private static async Task<(string OrderId, string Page)> OpenedOrderAsync(AdminBrowser admin, HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var target = AdminBrowser.RedirectTarget(response);
        Assert.Matches("^/admin/orders/details/[^/?]+$", target);
        return (target[(target.LastIndexOf('/') + 1)..], await admin.GetHtmlAsync(target));
    }

    private Task<int> OrderCountAsync(string variantId) =>
        ScalarAsync<int>("SELECT COUNT(*) FROM OrderItems WHERE VariantId = @id", ("@id", variantId));

    private async Task<(string Id, string Email, string Password)> NewCustomerAsync(string name)
    {
        var (id, email, password) = await CreateUserAsync($"c{Guid.NewGuid():N}@example.com");
        await ExecuteSqlAsync("UPDATE AspNetUsers SET FullName = @name WHERE Id = @id", ("@name", name), ("@id", id));
        return (id, email, password);
    }

    private static Task<HttpResponseMessage> FindAsync(AdminBrowser admin, string what, string term) =>
        admin.GetAsync($"/admin/orders/{what}?q={Uri.EscapeDataString(term)}");

    [Fact]
    public async Task The_form_opens_empty_with_a_new_submission_id_each_time_and_is_free_of_inline_code()
    {
        var admin = await NewAdminBrowserAsync();

        var first = await admin.GetHtmlAsync(NewPath);
        var second = await admin.GetHtmlAsync(NewPath);

        // The id is what makes a double click one order; a form that reused an id would swallow the next order.
        var id = AdminBrowser.FieldValue(first, "SubmissionId");
        Assert.Matches("^[0-9a-f]{32}$", id);
        Assert.NotEqual(id, AdminBrowser.FieldValue(second, "SubmissionId"));

        Assert.DoesNotMatch("<tr data-line data-variant-id=\"[^\"]+\"", first);
        Assert.Contains("data-lines-empty", first);
        Assert.Contains("South Sinai (Sharm El Sheikh)", first);
        Assert.Matches("data-confirm=\"[^\"]*taken out of stock", first);
        HtmlAssert.CspClean(first, "the new-order page");

        var list = await admin.GetHtmlAsync("/admin/orders");
        Assert.Contains($"href=\"{NewPath}\"", list);
    }

    [Fact]
    public async Task An_order_is_priced_by_the_server_whatever_the_form_says_and_takes_its_stock()
    {
        var admin = await NewAdminBrowserAsync();
        var cheap = await NewVariantAsync(price: 100m, stock: 5);
        var dear = await NewVariantAsync(price: 380m, stock: 10);

        var fields = Entry(NewSubmissionId(), new[] { (cheap, 1), (dear, 1) }, note: "Phone order, regular customer");
        // A form is only text. Whatever it claims about money must be ignored.
        fields.Add(new("Lines[0].UnitPrice", "0.01"));
        fields.Add(new("Lines[1].UnitPrice", "0.01"));
        fields.Add(new("Subtotal", "1.00"));
        fields.Add(new("DeliveryFee", "0"));
        fields.Add(new("Total", "1.00"));

        var (orderId, page) = await OpenedOrderAsync(admin, await CreateAsync(admin, fields));

        // 480 is under the free-delivery threshold, so the standard fee applies.
        Assert.Contains("placed. Its items are taken out of stock", page);
        Assert.Equal(480m, await ScalarAsync<decimal>("SELECT Subtotal FROM Orders WHERE Id = @id", ("@id", orderId)));
        Assert.Equal(530m, await ScalarAsync<decimal>("SELECT Total FROM Orders WHERE Id = @id", ("@id", orderId)));
        Assert.Contains(Egp(530m), page);
        Assert.Equal("Admin", await ScalarAsync<string>("SELECT Origin FROM Orders WHERE Id = @id", ("@id", orderId)));
        Assert.Equal("Pending", await ScalarAsync<string>("SELECT Status FROM Orders WHERE Id = @id", ("@id", orderId)));
        Assert.Contains("Phone order, regular customer", Decoded(page));

        Assert.Equal(4, await StockOfAsync(cheap));
        Assert.Equal(9, await StockOfAsync(dear));
    }

    [Fact]
    public async Task A_coupon_is_applied_by_the_server_and_a_waived_delivery_fee_is_left_off()
    {
        var admin = await NewAdminBrowserAsync();
        var apiAdmin = await NewAdminAsync();
        var code = await CreateCouponAsync(apiAdmin, $"PG{Guid.NewGuid():N}"[..12].ToUpperInvariant(), usageLimit: 5, percent: 10m);
        var variant = await NewVariantAsync(price: 380m, stock: 10);

        var (orderId, page) = await OpenedOrderAsync(
            admin, await CreateAsync(admin, Entry(NewSubmissionId(), new[] { (variant, 1) }, coupon: code.ToLowerInvariant(), waive: true)));

        // 380 less 10% is 342, and no delivery fee.
        Assert.Equal(342m, await ScalarAsync<decimal>("SELECT Total FROM Orders WHERE Id = @id", ("@id", orderId)));
        Assert.Equal(0m, await ScalarAsync<decimal>("SELECT DeliveryFee FROM Orders WHERE Id = @id", ("@id", orderId)));
        Assert.Equal(code, await ScalarAsync<string>("SELECT DiscountCode FROM Orders WHERE Id = @id", ("@id", orderId)));
        Assert.Equal(1, await CouponUsageAsync(code));
        Assert.Contains(code, page);
    }

    [Fact]
    public async Task An_order_can_be_attached_to_a_customer_account_and_shows_in_their_own_history()
    {
        var admin = await NewAdminBrowserAsync();
        var variant = await NewVariantAsync(price: 100m, stock: 5);
        var customer = await NewCustomerAsync("Lina Adel");

        var (orderId, page) = await OpenedOrderAsync(
            admin, await CreateAsync(admin, Entry(NewSubmissionId(), new[] { (variant, 1) }, customerId: customer.Id)));

        Assert.Contains($"href=\"/admin/customers/details/{customer.Id}\"", page);
        Assert.Contains(customer.Email, page);

        var session = NewSession();
        await session.LoginAsync(customer.Email, customer.Password);
        var mine = await ApiSession.ReadJsonAsync(await session.Client.GetAsync("/api/v1/customer/orders"));
        Assert.Contains(mine["orders"]!.AsArray(), order => order!["id"]!.GetValue<string>() == orderId);
    }

    [Fact]
    public async Task A_refused_form_comes_back_with_what_was_typed_and_the_reasons_beside_the_fields()
    {
        var admin = await NewAdminBrowserAsync();
        var variant = await NewVariantAsync(price: 100m, stock: 5);
        var submission = NewSubmissionId();

        var response = await CreateAsync(
            admin, Entry(submission, new[] { (variant, 2) }, fullName: "Hala Fathy", mobile: "123", street: "x"));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Matches(@"data-valmsg-for=""MobileNumber""[^>]*>[^<]*valid 11-digit Egyptian mobile number", html);
        Assert.Matches(@"data-valmsg-for=""StreetAddress""[^>]*>[^<]*detailed street address", html);

        // Nothing typed is lost, and the form can be posted again as the same one.
        Assert.Equal("Hala Fathy", AdminBrowser.FieldValue(html, "FullName"));
        Assert.Equal("123", AdminBrowser.FieldValue(html, "MobileNumber"));
        Assert.Equal(submission, AdminBrowser.FieldValue(html, "SubmissionId"));
        Assert.Contains($"<tr data-line data-variant-id=\"{variant}\"", html);
        Assert.Matches(@"name=""Lines\[0\]\.Quantity"" value=""2""", html);
        Assert.Contains(Egp(250m), html);

        Assert.Equal(5, await StockOfAsync(variant));
        Assert.Equal(0, await OrderCountAsync(variant));
    }

    [Fact]
    public async Task Stock_that_has_run_out_is_refused_on_the_items_and_the_same_form_can_then_be_sent_again()
    {
        var admin = await NewAdminBrowserAsync();
        var scarce = await NewVariantAsync(price: 100m, stock: 2);
        var submission = NewSubmissionId();

        var refused = await CreateAsync(admin, Entry(submission, new[] { (scarce, 3) }));
        var html = await refused.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Matches(@"data-valmsg-for=""Lines""[^>]*>[^<]*Only 2 remaining", Decoded(html));
        Assert.Matches(@"data-line-warning[^>]*>Only 2 in stock", html);
        Assert.Equal(2, await StockOfAsync(scarce));
        Assert.Equal(0, await OrderCountAsync(scarce));

        // The refusal released the form's id, so the corrected form goes through as the order it always was.
        await OpenedOrderAsync(admin, await CreateAsync(admin, Entry(submission, new[] { (scarce, 2) })));
        Assert.Equal(0, await StockOfAsync(scarce));
        Assert.Equal(1, await OrderCountAsync(scarce));
    }

    [Fact]
    public async Task Sending_the_same_form_twice_places_one_order()
    {
        var admin = await NewAdminBrowserAsync();
        var variant = await NewVariantAsync(price: 100m, stock: 5);
        var fields = Entry(NewSubmissionId(), new[] { (variant, 1) });

        var (firstId, _) = await OpenedOrderAsync(admin, await CreateAsync(admin, fields));
        var (secondId, page) = await OpenedOrderAsync(admin, await CreateAsync(admin, fields));

        Assert.Equal(firstId, secondId);
        Assert.Contains("was already placed from this form", page);
        Assert.Equal(4, await StockOfAsync(variant));
        Assert.Equal(1, await OrderCountAsync(variant));
    }

    [Fact]
    public async Task An_order_with_no_items_or_for_a_customer_who_is_not_one_is_refused_and_writes_nothing()
    {
        var admin = await NewAdminBrowserAsync();
        var variant = await NewVariantAsync(price: 100m, stock: 5);
        var (adminAccountId, _, _) = await CreateUserAsync($"a{Guid.NewGuid():N}@example.com", admin: true);

        var empty = await CreateAsync(admin, Entry(NewSubmissionId(), Array.Empty<(string, int)>()));
        Assert.Equal(HttpStatusCode.OK, empty.StatusCode);
        Assert.Matches(@"data-valmsg-for=""Lines""[^>]*>[^<]*Add at least one item", await empty.Content.ReadAsStringAsync());

        foreach (var notACustomer in new[] { "no-such-customer", adminAccountId })
        {
            var refused = await CreateAsync(admin, Entry(NewSubmissionId(), new[] { (variant, 1) }, customerId: notACustomer));
            var html = await refused.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
            Assert.Contains("Choose an existing customer account", html);
            // The refused account is not carried into the next attempt.
            Assert.Equal(string.Empty, AdminBrowser.FieldValue(html, "CustomerId"));
        }

        Assert.Equal(5, await StockOfAsync(variant));
        Assert.Equal(0, await OrderCountAsync(variant));
    }

    [Fact]
    public async Task The_item_search_offers_only_products_on_sale_with_their_price_and_stock()
    {
        var admin = await NewAdminBrowserAsync();
        var apiAdmin = await NewAdminAsync();
        var token = Guid.NewGuid().ToString("N")[..10];
        var sku = UniqueSku();

        await CreateProductAsync(
            apiAdmin, $"Findable {token} Lipstick", 123.5m,
            VariantPayload(null, sku, 123.5m, 7),
            VariantPayload(null, UniqueSku(), 123.5m, 3, isActive: false));
        var archived = await apiAdmin.SendAsync(
            HttpMethod.Post,
            "/api/v1/admin/products",
            await ProductPayloadAsync($"Findable {token} Archived", "x", 50m, new[] { VariantPayload(null, UniqueSku(), 50m, 9) }, status: "archived"));
        Assert.Equal(HttpStatusCode.Created, archived.StatusCode);

        var byName = await FindAsync(admin, "findvariants", token);
        Assert.Equal(HttpStatusCode.OK, byName.StatusCode);
        var found = Assert.Single((await ApiSession.ReadJsonAsync(byName)).AsArray())!;
        Assert.Equal(sku, found["sku"]!.GetValue<string>());
        Assert.Equal($"Findable {token} Lipstick", found["name"]!.GetValue<string>());
        Assert.Equal(Egp(123.5m), found["price"]!.GetValue<string>());
        Assert.Equal(7, found["stock"]!.GetValue<int>());
        Assert.Equal("Luma Signature", found["brand"]!.GetValue<string>());

        // The SKU finds it too, whatever the case it is typed in; one letter is not a search.
        var bySku = Assert.Single((await ApiSession.ReadJsonAsync(await FindAsync(admin, "findvariants", sku.ToLowerInvariant()))).AsArray())!;
        Assert.Equal(sku, bySku["sku"]!.GetValue<string>());
        Assert.Empty((await ApiSession.ReadJsonAsync(await FindAsync(admin, "findvariants", "f"))).AsArray());
    }

    [Fact]
    public async Task The_customer_search_finds_registered_customers_and_never_administrators()
    {
        var admin = await NewAdminBrowserAsync();
        var token = Guid.NewGuid().ToString("N")[..10];
        var customer = await NewCustomerAsync($"Quill {token} Customer");
        var (staffId, _, _) = await CreateUserAsync($"s{Guid.NewGuid():N}@example.com", admin: true);
        await ExecuteSqlAsync("UPDATE AspNetUsers SET FullName = @name WHERE Id = @id", ("@name", $"Quill {token} Staff"), ("@id", staffId));

        var found = Assert.Single((await ApiSession.ReadJsonAsync(await FindAsync(admin, "findcustomers", token))).AsArray())!;

        Assert.Equal(customer.Id, found["id"]!.GetValue<string>());
        Assert.Equal(customer.Email, found["email"]!.GetValue<string>());
        Assert.False(found["cannotSignIn"]!.GetValue<bool>());
        Assert.Empty((await ApiSession.ReadJsonAsync(await FindAsync(admin, "findcustomers", "q"))).AsArray());
    }

    [Fact]
    public async Task A_new_order_can_start_from_a_customer_with_the_saved_addresses_ready_to_use()
    {
        var admin = await NewAdminBrowserAsync();
        var customer = await NewCustomerAsync("Dina Wahba");
        var session = NewSession();
        await session.LoginAsync(customer.Email, customer.Password);
        foreach (var (label, isDefault) in new[] { ("Home", true), ("Office", false) })
        {
            var added = await session.SendAsync(HttpMethod.Post, "/api/v1/customer/addresses", new
            {
                label,
                fullName = $"Dina at {label}",
                mobileNumber = "01099998888",
                governorate = "Giza",
                city = "Dokki",
                streetAddress = $"{label} Street 5",
                buildingApt = "Flat 9",
                deliveryNotes = (string?)null,
                isDefault
            });
            Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        }

        // The customer's own page offers the shortcut; it opens the form with the account and the default address filled in.
        Assert.Contains($"href=\"{NewPath}?customer={customer.Id}\"", await admin.GetHtmlAsync($"/admin/customers/details/{customer.Id}"));
        var html = await admin.GetHtmlAsync($"{NewPath}?customer={customer.Id}");

        Assert.Equal(customer.Id, AdminBrowser.FieldValue(html, "CustomerId"));
        Assert.Contains($"Dina Wahba ({customer.Email})", Decoded(html));
        Assert.Equal("Dina at Home", AdminBrowser.FieldValue(html, "FullName"));
        Assert.Equal("Dokki", AdminBrowser.FieldValue(html, "City"));
        Assert.Equal("Home Street 5", AdminBrowser.FieldValue(html, "StreetAddress"));
        Assert.Matches(@"<option(?=[^>]*\sselected)[^>]*value=""Giza""", html);

        // The script fills the delivery fields from these.
        var book = await ApiSession.ReadJsonAsync(await admin.GetAsync($"/admin/orders/customeraddresses?customerId={customer.Id}"));
        Assert.Equal(new[] { "Home", "Office" }, book["addresses"]!.AsArray().Select(a => a!["label"]!.GetValue<string>()).OrderBy(x => x).ToArray());
        Assert.True(Assert.Single(book["addresses"]!.AsArray(), a => a!["label"]!.GetValue<string>() == "Home")!["isDefault"]!.GetValue<bool>());

        // An unknown account, and an administrator's account, are no customers.
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/admin/orders/customeraddresses?customerId=nobody")).StatusCode);
        var (staffId, _, _) = await CreateUserAsync($"s{Guid.NewGuid():N}@example.com", admin: true);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/admin/orders/customeraddresses?customerId={staffId}")).StatusCode);
        Assert.Equal(string.Empty, AdminBrowser.FieldValue(await admin.GetHtmlAsync($"{NewPath}?customer={staffId}"), "CustomerId"));
    }

    [Fact]
    public async Task The_live_figures_are_the_servers_and_the_call_needs_the_antiforgery_token()
    {
        var admin = await NewAdminBrowserAsync();
        var apiAdmin = await NewAdminAsync();
        var code = await CreateCouponAsync(apiAdmin, $"PV{Guid.NewGuid():N}"[..12].ToUpperInvariant(), usageLimit: 5, percent: 10m);
        var variant = await NewVariantAsync(price: 100m, stock: 5);

        async Task<JsonNode> PreviewAsync(object lines, string? coupon = null, bool waive = false)
        {
            var response = await admin.PostJsonAsync(
                PreviewPath, new { lines, discountCode = coupon, waiveDeliveryFee = waive }, tokenPage: NewPath);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await ApiSession.ReadJsonAsync(response);
        }

        var plain = await PreviewAsync(new[] { new { variantId = variant, quantity = 2 } });
        Assert.True(plain["ok"]!.GetValue<bool>());
        Assert.Equal(Egp(200m), plain["totals"]!["subtotal"]!.GetValue<string>());
        Assert.Equal(Egp(50m), plain["totals"]!["delivery"]!.GetValue<string>());
        Assert.Equal(Egp(250m), plain["totals"]!["total"]!.GetValue<string>());
        Assert.Null(plain["totals"]!["discount"]);
        var line = Assert.Single(plain["totals"]!["lines"]!.AsArray())!;
        Assert.Equal(variant, line["variantId"]!.GetValue<string>());
        Assert.Equal(Egp(100m), line["unitPrice"]!.GetValue<string>());
        Assert.Equal(Egp(200m), line["lineTotal"]!.GetValue<string>());
        Assert.Equal(5, line["stock"]!.GetValue<int>());

        var discounted = await PreviewAsync(new[] { new { variantId = variant, quantity = 2 } }, code, waive: true);
        Assert.Equal("-" + Egp(20m), discounted["totals"]!["discount"]!.GetValue<string>());
        Assert.Equal(code, discounted["totals"]!["discountCode"]!.GetValue<string>());
        Assert.Equal("Free", discounted["totals"]!["delivery"]!.GetValue<string>());
        Assert.Equal(Egp(180m), discounted["totals"]!["total"]!.GetValue<string>());

        // A coupon that does not apply is a note beside the figures, not a failure of the call.
        var unknown = await PreviewAsync(new[] { new { variantId = variant, quantity = 1 } }, "NO-SUCH-COUPON");
        Assert.True(unknown["ok"]!.GetValue<bool>());
        Assert.NotEmpty(unknown["totals"]!["issues"]!.AsArray());

        // Expected "no"s are answers, not errors: an empty list, an item that is gone.
        var empty = await PreviewAsync(Array.Empty<object>());
        Assert.False(empty["ok"]!.GetValue<bool>());
        Assert.False(string.IsNullOrWhiteSpace(empty["message"]!.GetValue<string>()));
        var gone = await PreviewAsync(new[] { new { variantId = "no-such-variant", quantity = 1 } });
        Assert.False(gone["ok"]!.GetValue<bool>());

        var forged = await admin.PostJsonAsync(
            PreviewPath, new { lines = new[] { new { variantId = variant, quantity = 1 } } }, tokenPage: NewPath, withToken: false);
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
    }
}
