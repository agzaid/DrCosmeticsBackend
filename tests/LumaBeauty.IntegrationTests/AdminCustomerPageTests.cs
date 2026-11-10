using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LumaBeauty.Api.Areas.Admin.Infrastructure;
using LumaBeauty.IntegrationTests.Infrastructure;

namespace LumaBeauty.IntegrationTests;

/// <summary>The customer pages: who is listed, what the figures say, and what blocking really does to an account.</summary>
public sealed class AdminCustomerPageTests : AdminAreaTestBase
{
    private const string Cancelled = "Cancelled";

    public AdminCustomerPageTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private sealed record Customer(string Id, string Email, string Password, string Name);

    private static string Token() => Guid.NewGuid().ToString("N")[..8];

    private static string Egp(decimal amount) => amount.ToString("N2", CultureInfo.InvariantCulture) + " EGP";

    private async Task<Customer> NewCustomerAsync(string name, string? mobile = null)
    {
        var (id, email, password) = await CreateUserAsync($"c{Guid.NewGuid():N}@example.com");
        await ExecuteSqlAsync(
            "UPDATE AspNetUsers SET FullName = @name, MobileNumber = @mobile WHERE Id = @id",
            ("@name", name), ("@mobile", (object?)mobile ?? DBNull.Value), ("@id", id));
        return new Customer(id, email, password, name);
    }

    private async Task<ApiSession> SignedInAsync(Customer customer)
    {
        var session = NewSession();
        await session.LoginAsync(customer.Email, customer.Password);
        return session;
    }

    private static async Task<HttpResponseMessage> TryApiLoginAsync(ApiSession session, string email, string password)
    {
        await session.RefreshCsrfAsync();
        return await session.SendAsync(HttpMethod.Post, "/api/v1/auth/login", new { email, password });
    }

    private async Task<(string OrderId, decimal Total)> PlaceAsync(ApiSession session, string variantId, int quantity)
    {
        var items = new[] { (variantId, quantity) };
        var quote = await session.QuoteAsync(items);
        var response = await session.PlaceOrderAsync(
            quote["quoteToken"]!.GetValue<string>(), NewIdempotencyKey(), items);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var order = (await ApiSession.ReadJsonAsync(response))["order"]!;
        return (order["id"]!.GetValue<string>(), (decimal)order["total"]!);
    }

    private async Task CancelAsync(string orderId)
    {
        var admin = await NewAdminAsync();
        Assert.Equal(HttpStatusCode.OK, (await PatchStatusAsync(admin, orderId, Cancelled)).StatusCode);
    }

    private static string RowOf(string html, string email)
    {
        var match = Regex.Match(html, $"<tr data-customer=\"{Regex.Escape(email)}\"[^>]*>(?<row>.*?)</tr>", RegexOptions.Singleline);
        Assert.True(match.Success, $"no row for {email} in the list");
        return match.Groups["row"].Value;
    }

    private static string Cell(string row, string marker) =>
        WebUtility.HtmlDecode(Regex.Match(row, $"{marker}>\\s*(?<value>[^<]*?)\\s*<", RegexOptions.Singleline).Groups["value"].Value);

    private static IEnumerable<string> RowEmails(string html) =>
        Regex.Matches(html, "<tr data-customer=\"(?<email>[^\"]*)\"").Select(match => match.Groups["email"].Value);

    private static string Total(string html, string kind) =>
        Regex.Match(html, $"data-total=\"{kind}\">(?<value>[^<]*)<").Groups["value"].Value;

    private Task<HttpResponseMessage> PostAsync(AdminBrowser admin, string action, string id, string tokenPage) =>
        admin.PostFormAsync($"/admin/customers/{action}/{id}", new { }, tokenPage: tokenPage);

    private Task<int> LockoutYearAsync(string id) =>
        ScalarAsync<int>("SELECT ISNULL(YEAR(LockoutEnd), 0) FROM AspNetUsers WHERE Id = @id", ("@id", id));

    private Task<string> StampOfAsync(string id) =>
        ScalarAsync<string>("SELECT SecurityStamp FROM AspNetUsers WHERE Id = @id", ("@id", id));

    [Fact]
    public async Task The_list_shows_customers_only_with_order_figures_that_match_the_orders_placed()
    {
        var admin = await NewAdminBrowserAsync();
        var token = Token();
        var variant = await NewVariantAsync(price: 100m, stock: 100);

        var buyer = await NewCustomerAsync($"Buyer {token}", "01011112222");
        var session = await SignedInAsync(buyer);
        var first = await PlaceAsync(session, variant, 1);
        var second = await PlaceAsync(session, variant, 2);
        var third = await PlaceAsync(session, variant, 3);
        await CancelAsync(second.OrderId);

        var onlyCancelled = await NewCustomerAsync($"Regretful {token}");
        var regretful = await SignedInAsync(onlyCancelled);
        await CancelAsync((await PlaceAsync(regretful, variant, 1)).OrderId);

        var browser = await NewCustomerAsync($"Browser {token}");
        var (_, adminEmail, _) = await CreateUserAsync($"admin-{token}-{Guid.NewGuid():N}@example.com", admin: true);
        await ExecuteSqlAsync("UPDATE AspNetUsers SET FullName = @name WHERE Email = @email", ("@name", $"Boss {token}"), ("@email", adminEmail));

        var html = await admin.GetHtmlAsync($"/admin/customers?q={token}");

        Assert.Equal(
            new[] { buyer.Email, browser.Email, onlyCancelled.Email }.OrderBy(email => email),
            RowEmails(html).OrderBy(email => email));
        Assert.DoesNotContain(adminEmail, html);

        var buyerRow = RowOf(html, buyer.Email);
        var expectedSpent = first.Total + third.Total;
        Assert.Equal(expectedSpent, await ScalarAsync<decimal>(
            "SELECT SUM(Total) FROM Orders WHERE CustomerId = @id AND Status <> 'Cancelled'", ("@id", buyer.Id)));
        Assert.Equal("3", Cell(buyerRow, "data-orders"));
        Assert.Equal(Egp(expectedSpent), Cell(buyerRow, "data-spent"));
        var lastOrder = await ScalarAsync<DateTime>("SELECT MAX(CreatedAtUtc) FROM Orders WHERE CustomerId = @id", ("@id", buyer.Id));
        Assert.Equal(AdminFormat.Date(DateTime.SpecifyKind(lastOrder, DateTimeKind.Utc)), Cell(buyerRow, "data-last-order"));
        Assert.Contains("01011112222", buyerRow);
        Assert.Contains("Active", buyerRow);

        var regretfulRow = RowOf(html, onlyCancelled.Email);
        Assert.Equal("1", Cell(regretfulRow, "data-orders"));
        Assert.Equal(Egp(0m), Cell(regretfulRow, "data-spent"));

        var browserRow = RowOf(html, browser.Email);
        Assert.Equal("0", Cell(browserRow, "data-orders"));
        Assert.Equal(Egp(0m), Cell(browserRow, "data-spent"));
        Assert.Equal("—", Cell(browserRow, "data-last-order"));
    }

    [Fact]
    public async Task A_customer_is_found_by_name_by_e_mail_and_by_mobile_number()
    {
        var admin = await NewAdminBrowserAsync();
        var token = Token();
        var mobile = "012" + Random.Shared.Next(10_000_000, 99_999_999);
        var wanted = await NewCustomerAsync($"Fatima {token}", mobile);
        var other = await NewCustomerAsync($"Nadia {token}", "01500000000");

        var byName = await admin.GetHtmlAsync($"/admin/customers?q=Fatima+{token}");
        var byMobile = await admin.GetHtmlAsync($"/admin/customers?q={mobile}");
        var byEmail = await admin.GetHtmlAsync($"/admin/customers?q={Uri.EscapeDataString(wanted.Email)}");
        var nothing = await admin.GetHtmlAsync($"/admin/customers?q=nobody-{Guid.NewGuid():N}");

        foreach (var html in new[] { byName, byMobile, byEmail })
        {
            Assert.Equal(new[] { wanted.Email }, RowEmails(html));
            Assert.DoesNotContain(other.Email, html);
        }

        Assert.Empty(RowEmails(nothing));
        Assert.Contains("data-empty=\"customers\"", nothing);
        Assert.Equal(mobile, AdminBrowser.FieldValue(byMobile, "q"));
    }

    [Fact]
    public async Task The_state_filter_separates_active_customers_from_blocked_ones()
    {
        var admin = await NewAdminBrowserAsync();
        var token = Token();
        var active = await NewCustomerAsync($"Active {token}");
        var blocked = await NewCustomerAsync($"Blocked {token}");
        Assert.Equal(
            HttpStatusCode.Redirect,
            (await PostAsync(admin, "block", blocked.Id, $"/admin/customers/details/{blocked.Id}")).StatusCode);

        var blockedList = await admin.GetHtmlAsync($"/admin/customers?q={token}&state=blocked");
        var activeList = await admin.GetHtmlAsync($"/admin/customers?q={token}&state=active");
        var everyone = await admin.GetHtmlAsync($"/admin/customers?q={token}&state=bogus");

        Assert.Equal(new[] { blocked.Email }, RowEmails(blockedList));
        Assert.Contains("Blocked", RowOf(blockedList, blocked.Email));
        Assert.Equal(new[] { active.Email }, RowEmails(activeList));
        Assert.Equal(2, RowEmails(everyone).Count());
    }

    [Fact]
    public async Task The_list_pages_by_twenty_five_and_keeps_the_search_in_the_page_links()
    {
        var admin = await NewAdminBrowserAsync();
        var token = Token();
        var created = new List<Customer>();
        for (var number = 1; number <= 27; number++)
        {
            created.Add(await NewCustomerAsync($"Pager {token} {number:00}"));
        }

        var first = await admin.GetHtmlAsync($"/admin/customers?q={token}");
        var second = await admin.GetHtmlAsync($"/admin/customers?q={token}&page=2");
        var beyond = await admin.GetHtmlAsync($"/admin/customers?q={token}&page=9");

        Assert.Equal(created.Take(25).Select(c => c.Email), RowEmails(first));
        Assert.Equal(created.Skip(25).Select(c => c.Email), RowEmails(second));
        Assert.Equal(RowEmails(second), RowEmails(beyond));
        Assert.Contains("Showing 26-27 of 27", second);
        Assert.Matches($"href=\"[^\"]*q={token}(?:&amp;|&)page=2\"", first);
    }

    [Fact]
    public async Task The_details_page_shows_the_profile_addresses_wishlist_and_the_latest_orders()
    {
        var admin = await NewAdminBrowserAsync();
        var token = Token();
        var variant = await NewVariantAsync(price: 100m, stock: 200);
        var customer = await NewCustomerAsync($"Layla {token}", "01099998888");
        var session = await SignedInAsync(customer);

        foreach (var (label, isDefault) in new[] { ("Home", true), ("Office", false) })
        {
            var added = await session.SendAsync(HttpMethod.Post, "/api/v1/customer/addresses", new
            {
                label,
                fullName = $"Layla at {label}",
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

        Assert.Equal(HttpStatusCode.NoContent, (await session.SendAsync(HttpMethod.Put, "/api/v1/customer/wishlist/prod-1")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await session.SendAsync(HttpMethod.Put, "/api/v1/customer/wishlist/prod-2")).StatusCode);

        var placed = new List<(string OrderId, decimal Total)>();
        for (var number = 1; number <= 21; number++)
        {
            placed.Add(await PlaceAsync(session, variant, 1));
        }

        await CancelAsync(placed[20].OrderId);
        var numbers = new List<string>();
        foreach (var order in placed)
        {
            numbers.Add(await ScalarAsync<string>("SELECT OrderNumber FROM Orders WHERE Id = @id", ("@id", order.OrderId)));
        }

        var html = await admin.GetHtmlAsync($"/admin/customers/details/{customer.Id}");

        Assert.Contains($"Layla {token}", html);
        Assert.Contains(customer.Email, html);
        Assert.Contains("01099998888", html);
        Assert.Matches(@"data-access=""active""", html);

        var addresses = Regex.Matches(html, "<li class=\"list-group-item\" data-address>(?<body>.*?)</li>", RegexOptions.Singleline)
            .Select(match => match.Groups["body"].Value)
            .ToList();
        Assert.Equal(2, addresses.Count);
        var home = Assert.Single(addresses, body => body.Contains("Home Street 5"));
        var office = Assert.Single(addresses, body => body.Contains("Office Street 5"));
        Assert.Contains("data-default", home);
        Assert.DoesNotContain("data-default", office);
        Assert.Contains("Dokki", home);

        Assert.Equal("2", Total(html, "wishlist"));
        Assert.Equal("21", Total(html, "orders"));
        var spent = placed.Take(20).Sum(order => order.Total);
        Assert.Equal(Egp(spent), Total(html, "spent"));
        Assert.Equal(Egp(Math.Round(spent / 20, 2, MidpointRounding.AwayFromZero)), Total(html, "average"));
        Assert.Contains("Showing the latest 20 of 21 orders", html);
        Assert.Contains("1 of the orders were cancelled", html);

        // The 20 newest orders, not the oldest: the first order placed is the one left out.
        var shown = Regex.Matches(html, "<tr data-order=\"(?<number>[^\"]*)\"").Select(match => match.Groups["number"].Value).ToList();
        Assert.Equal(20, shown.Count);
        Assert.DoesNotContain(numbers[0], shown);
        Assert.Equal(numbers.Skip(1).OrderBy(n => n), shown.OrderBy(n => n));
        Assert.Matches($"data-order=\"{numbers[20]}\".*?badge-soft-danger\">Cancelled", html.Replace("\r", string.Empty).Replace("\n", " "));
    }

    [Fact]
    public async Task A_customer_without_addresses_or_orders_shows_empty_states()
    {
        var admin = await NewAdminBrowserAsync();
        var customer = await NewCustomerAsync($"Newcomer {Token()}");

        var html = await admin.GetHtmlAsync($"/admin/customers/details/{customer.Id}");

        Assert.Contains("data-empty=\"addresses\"", html);
        Assert.Contains("data-empty=\"orders\"", html);
        Assert.Equal("0", Total(html, "orders"));
        Assert.Equal(Egp(0m), Total(html, "spent"));
        Assert.Equal(Egp(0m), Total(html, "average"));
    }

    [Fact]
    public async Task Blocking_ends_the_sessions_at_once_stops_sign_in_and_unblocking_restores_it()
    {
        var admin = await NewAdminBrowserAsync();
        var customer = await NewCustomerAsync($"Mona {Token()}");
        var session = await SignedInAsync(customer);
        Assert.Equal(HttpStatusCode.OK, (await session.Client.GetAsync("/api/v1/auth/me")).StatusCode);
        var stampBefore = await StampOfAsync(customer.Id);
        var details = $"/admin/customers/details/{customer.Id}";

        var blocked = await PostAsync(admin, "block", customer.Id, details);

        Assert.Equal(HttpStatusCode.Redirect, blocked.StatusCode);
        Assert.Equal(details, AdminBrowser.RedirectTarget(blocked));
        var page = await admin.GetHtmlAsync(details);
        Assert.Contains($"{customer.Name} is blocked.", page);
        Assert.Matches(@"data-access=""blocked""", page);
        Assert.Contains("data-action=\"unblock\"", page);
        Assert.DoesNotContain("data-action=\"block\"", page);

        // What Identity holds: locked out until further notice, with a new stamp that kills every issued cookie.
        Assert.Equal(9999, await LockoutYearAsync(customer.Id));
        Assert.True(await ScalarAsync<bool>("SELECT LockoutEnabled FROM AspNetUsers WHERE Id = @id", ("@id", customer.Id)));
        Assert.NotEqual(stampBefore, await StampOfAsync(customer.Id));

        // The cookie issued before the block stops working immediately, on the very next request.
        Assert.Equal(HttpStatusCode.Unauthorized, (await session.Client.GetAsync("/api/v1/auth/me")).StatusCode);

        // And the correct password no longer signs in. The customer is told why, which a stranger guessing at the address is not:
        // a wrong password gets the usual answer, and no number of them counts against the block (counting would end it early).
        var guess = NewSession();
        for (var attempt = 0; attempt < 6; attempt++)
        {
            var wrong = await TryApiLoginAsync(guess, customer.Email, "NotThePassword1");
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
            Assert.Equal("Invalid email or password", (await ApiSession.ReadJsonAsync(wrong))["detail"]!.GetValue<string>());
        }

        Assert.Equal(9999, await LockoutYearAsync(customer.Id));

        var fresh = NewSession();
        var refused = await TryApiLoginAsync(fresh, customer.Email, customer.Password);
        Assert.Equal(HttpStatusCode.Locked, refused.StatusCode);
        Assert.Contains("blocked", (await ApiSession.ReadJsonAsync(refused))["detail"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.Unauthorized, (await fresh.Client.GetAsync("/api/v1/auth/me")).StatusCode);

        var unblocked = await PostAsync(admin, "unblock", customer.Id, details);

        Assert.Equal(HttpStatusCode.Redirect, unblocked.StatusCode);
        Assert.Contains($"{customer.Name} is unblocked", await admin.GetHtmlAsync(details));
        Assert.Equal(0, await LockoutYearAsync(customer.Id));
        Assert.Equal(0, await ScalarAsync<int>("SELECT AccessFailedCount FROM AspNetUsers WHERE Id = @id", ("@id", customer.Id)));

        var again = NewSession();
        Assert.Equal(HttpStatusCode.OK, (await TryApiLoginAsync(again, customer.Email, customer.Password)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await again.Client.GetAsync("/api/v1/auth/me")).StatusCode);

        // Unblocking does not resurrect the old cookie: that session stays ended.
        Assert.Equal(HttpStatusCode.Unauthorized, (await session.Client.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Unblocking_forgets_failed_attempts_and_clears_an_automatic_lockout_too()
    {
        var admin = await NewAdminBrowserAsync();
        var token = Token();
        var customer = await NewCustomerAsync($"Locked {token}");
        var session = NewSession();
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await TryApiLoginAsync(session, customer.Email, "NotThePassword1");
        }

        Assert.Equal(HttpStatusCode.Locked, (await TryApiLoginAsync(session, customer.Email, customer.Password)).StatusCode);
        var details = $"/admin/customers/details/{customer.Id}";

        var page = await admin.GetHtmlAsync(details);
        var row = RowOf(await admin.GetHtmlAsync($"/admin/customers?q={token}"), customer.Email);

        Assert.Matches(@"data-access=""lockedtemporarily""", page);
        Assert.Contains("Locked out", row);
        Assert.Contains("Clear lockout", page);

        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(admin, "unblock", customer.Id, details)).StatusCode);

        Assert.Equal(0, await LockoutYearAsync(customer.Id));
        Assert.Equal(HttpStatusCode.OK, (await TryApiLoginAsync(session, customer.Email, customer.Password)).StatusCode);
    }

    [Fact]
    public async Task Administrators_are_not_listed_and_a_forged_request_for_one_changes_nothing()
    {
        var admin = await NewAdminBrowserAsync();
        var token = Token();
        var (adminId, adminEmail, adminPassword) = await CreateUserAsync($"boss-{token}@example.com", admin: true);
        await ExecuteSqlAsync("UPDATE AspNetUsers SET FullName = @name WHERE Id = @id", ("@name", $"Boss {token}"), ("@id", adminId));
        var (dualId, dualEmail, _) = await CreateUserAsync($"dual-{token}@example.com");
        await ExecuteSqlAsync("UPDATE AspNetUsers SET FullName = @name WHERE Id = @id", ("@name", $"Dual {token}"), ("@id", dualId));
        await ExecuteSqlAsync(
            "INSERT INTO AspNetUserRoles (UserId, RoleId) SELECT @id, Id FROM AspNetRoles WHERE Name = 'admin'", ("@id", dualId));
        var customer = await NewCustomerAsync($"Real {token}");
        var tokenPage = $"/admin/customers/details/{customer.Id}";
        var stampBefore = await StampOfAsync(adminId);

        var list = await admin.GetHtmlAsync($"/admin/customers?q={token}");
        Assert.Equal(new[] { customer.Email }, RowEmails(list));
        Assert.DoesNotContain(adminEmail, list);
        Assert.DoesNotContain(dualEmail, list);

        foreach (var id in new[] { adminId, dualId })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/admin/customers/details/{id}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(admin, "block", id, tokenPage)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(admin, "unblock", id, tokenPage)).StatusCode);
            Assert.Equal(0, await LockoutYearAsync(id));
        }

        Assert.Equal(stampBefore, await StampOfAsync(adminId));
        var login = NewBrowser();
        Assert.StartsWith("/admin", await login.SignInAsync(adminEmail, adminPassword));
    }

    [Fact]
    public async Task Only_a_post_with_the_antiforgery_token_blocks_and_an_unknown_customer_is_a_404_page()
    {
        var admin = await NewAdminBrowserAsync();
        var customer = await NewCustomerAsync($"Careful {Token()}");

        // A link or an image tag can issue a GET from any page: it must not be able to block anybody.
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/admin/customers/block/{customer.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/admin/customers/unblock/{customer.Id}")).StatusCode);

        var forged = await admin.Client.PostAsync($"/admin/customers/block/{customer.Id}", new FormUrlEncodedContent(new Dictionary<string, string>()));
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        Assert.Equal(0, await LockoutYearAsync(customer.Id));

        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/admin/customers/details/no-such-customer")).StatusCode);
        var tokenPage = $"/admin/customers/details/{customer.Id}";
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(admin, "block", "no-such-customer", tokenPage)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(admin, "unblock", "no-such-customer", tokenPage)).StatusCode);
    }

    [Fact]
    public async Task The_pages_are_free_of_inline_script_and_external_code()
    {
        var admin = await NewAdminBrowserAsync();
        var variant = await NewVariantAsync(price: 100m, stock: 20);
        var customer = await NewCustomerAsync($"Clean {Token()}");
        await PlaceAsync(await SignedInAsync(customer), variant, 1);
        var details = $"/admin/customers/details/{customer.Id}";

        var paths = new List<string> { "/admin/customers", $"/admin/customers?q={customer.Email}&state=active", details };
        foreach (var path in paths)
        {
            HtmlAssert.CspClean(await admin.GetHtmlAsync(path), path);
        }

        await PostAsync(admin, "block", customer.Id, details);
        HtmlAssert.CspClean(await admin.GetHtmlAsync(details), details + " (blocked)");
        HtmlAssert.CspClean(await admin.GetHtmlAsync("/admin/customers?state=blocked"), "blocked list");
    }
}
