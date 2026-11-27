using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using LumaBeauty.IntegrationTests.Infrastructure;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// The order pages: list, details, the status and cash actions, and the printable slip. Orders are placed through the
/// storefront API like a customer would; the pages are driven like an administrator's browser; what is asserted is the
/// page and what the rest of the system (database, stock, the customer's own view) now says.
/// </summary>
public sealed class AdminOrderPageTests : AdminAreaTestBase
{
    public AdminOrderPageTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private static string Money(decimal amount) => amount.ToString("N2", CultureInfo.InvariantCulture) + " EGP";

    private static string DetailsPath(PlacedOrder order) => $"/admin/orders/details/{order.OrderId}";

    private static string Decoded(string html) => WebUtility.HtmlDecode(html);

    private async Task<(AdminBrowser Admin, string AdminId)> SignedInAdminAsync()
    {
        var (adminId, email, password) = await CreateUserAsync($"admin-{Guid.NewGuid():N}@example.com", admin: true);
        var browser = NewBrowser();
        await browser.SignInAsync(email, password);
        return (browser, adminId);
    }

    private async Task<PlacedOrder> PlaceAsync(string? variantId = null, int quantity = 1, string? coupon = null)
    {
        variantId ??= await NewVariantAsync(price: 380m, stock: 30);
        return await PlaceOrderAsync(new[] { (variantId, quantity) }, coupon);
    }

    private Task<string> StatusOfAsync(PlacedOrder order) =>
        ScalarAsync<string>("SELECT Status FROM Orders WHERE Id = @id", ("@id", order.OrderId));

    private Task<string> PaymentOfAsync(PlacedOrder order) =>
        ScalarAsync<string>("SELECT PaymentStatus FROM Orders WHERE Id = @id", ("@id", order.OrderId));

    private async Task<string[]> HistoryOfAsync(PlacedOrder order) =>
        StatusHistoryOf(await ReadOrderAsync(order.Buyer, order.OrderId));

    private static Task<HttpResponseMessage> ChangeStatusAsync(
        AdminBrowser admin, PlacedOrder order, string status, string note = "") =>
        admin.PostFormAsync(
            $"/admin/orders/changestatus/{order.OrderId}", new { Status = status, Note = note }, tokenPage: DetailsPath(order));

    private static Task<HttpResponseMessage> CollectCashAsync(AdminBrowser admin, PlacedOrder order, string amount) =>
        admin.PostFormAsync(
            $"/admin/orders/collectpayment/{order.OrderId}", new { Amount = amount }, tokenPage: DetailsPath(order));

    /// <summary>Asserts the post redirected back to the order's page and returns that page (with the flash message).</summary>
    private static async Task<string> FollowBackAsync(AdminBrowser admin, PlacedOrder order, HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(DetailsPath(order), AdminBrowser.RedirectTarget(response));
        return await admin.GetHtmlAsync(DetailsPath(order));
    }

    private async Task MoveAsync(AdminBrowser admin, PlacedOrder order, params string[] statuses)
    {
        foreach (var status in statuses)
        {
            var page = await FollowBackAsync(admin, order, await ChangeStatusAsync(admin, order, status));
            Assert.Contains($"is now {status}.", page);
        }
    }

    private static int TabCount(string html, string tab) =>
        int.Parse(Regex.Match(html, $"data-tab=\"{tab}\"[\\s\\S]*?\\((\\d+)\\)").Groups[1].Value, CultureInfo.InvariantCulture);

    private static int RowCount(string html) => Regex.Matches(html, "<tr data-order=\"").Count;

    private static string RowOf(string html, PlacedOrder order)
    {
        var row = Regex.Match(html, $"<tr data-order=\"{Regex.Escape(order.OrderNumber)}\".*?</tr>", RegexOptions.Singleline);
        Assert.True(row.Success, $"order {order.OrderNumber} is not listed");
        return row.Value;
    }

    private static bool Lists(string html, PlacedOrder order) => html.Contains($"<tr data-order=\"{order.OrderNumber}\"");

    private static bool OffersStatus(string html, string status) => html.Contains($"data-status-form=\"{status}\"");

    [Fact]
    public async Task The_list_shows_each_order_with_customer_items_total_and_both_pills()
    {
        var (admin, _) = await SignedInAdminAsync();
        var order = await PlaceAsync(quantity: 3);
        await ExecuteSqlAsync(
            "UPDATE Orders SET AddressFullName = @name, AddressMobileNumber = @mobile WHERE Id = @id",
            ("@name", "Mona Zaki"), ("@mobile", "01299887766"), ("@id", order.OrderId));

        var row = RowOf(await admin.GetHtmlAsync("/admin/orders"), order);

        Assert.Contains("Mona Zaki", row);
        Assert.Contains("01299887766", row);
        Assert.Matches(@"<td class=""text-end"">3</td>", row);
        Assert.Contains(Money(order.Total), row);
        Assert.Matches(@"badge-soft-secondary"">Unpaid</span>", row);
        Assert.Matches(@"badge-soft-warning"">Pending</span>", row);
        Assert.Contains($"href=\"{DetailsPath(order)}\"", row);
    }

    [Fact]
    public async Task An_order_email_that_is_more_than_an_address_is_shown_as_text_never_as_a_mail_link()
    {
        var (admin, _) = await SignedInAdminAsync();
        var order = await PlaceAsync();
        Assert.Matches("href=\"mailto:[^\"?]+@[^\"?]+\"", await admin.GetHtmlAsync(DetailsPath(order)));

        // Guest checkout keeps whatever e-mail text it was given. A link must not hand an administrator a message
        // somebody else composed (bcc, subject, body).
        await ExecuteSqlAsync(
            "UPDATE Orders SET CustomerEmail = @email WHERE Id = @id",
            ("@email", "a@b.example?bcc=attacker@evil.example&subject=Refund"), ("@id", order.OrderId));
        var html = await admin.GetHtmlAsync(DetailsPath(order));

        Assert.DoesNotContain("mailto:", html);
        Assert.Contains("attacker@evil.example", Decoded(html));
    }

    [Fact]
    public async Task Status_tabs_count_and_filter_orders_as_they_move_through_the_lifecycle()
    {
        var (admin, _) = await SignedInAdminAsync();
        var before = await admin.GetHtmlAsync("/admin/orders");
        var stay = await PlaceAsync();
        var move = await PlaceAsync();

        var placed = await admin.GetHtmlAsync("/admin/orders");
        Assert.Equal(TabCount(before, "all") + 2, TabCount(placed, "all"));
        Assert.Equal(TabCount(before, "Pending") + 2, TabCount(placed, "Pending"));

        await MoveAsync(admin, move, "Confirmed");

        var after = await admin.GetHtmlAsync("/admin/orders");
        Assert.Equal(TabCount(before, "all") + 2, TabCount(after, "all"));
        Assert.Equal(TabCount(before, "Pending") + 1, TabCount(after, "Pending"));
        Assert.Equal(TabCount(before, "Confirmed") + 1, TabCount(after, "Confirmed"));

        var pending = await admin.GetHtmlAsync("/admin/orders?status=Pending");
        Assert.True(Lists(pending, stay));
        Assert.False(Lists(pending, move));
        var confirmed = await admin.GetHtmlAsync("/admin/orders?status=Confirmed");
        Assert.True(Lists(confirmed, move));
        Assert.False(Lists(confirmed, stay));
        Assert.Matches(@"data-tab=""Confirmed""", confirmed);
        Assert.Matches(@"nav-link active""\s+data-tab=""Confirmed""", confirmed);

        // A status that does not exist is the "All" tab, not an error.
        var unknown = await admin.GetHtmlAsync("/admin/orders?status=Bogus");
        Assert.True(Lists(unknown, stay));
        Assert.True(Lists(unknown, move));
    }

    [Fact]
    public async Task Search_finds_an_order_by_number_customer_name_or_mobile_and_keeps_the_tab()
    {
        var (admin, _) = await SignedInAdminAsync();
        var target = await PlaceAsync();
        var other = await PlaceAsync();
        var token = Guid.NewGuid().ToString("N")[..8];
        var mobile = "015" + Random.Shared.NextInt64(10_000_000, 99_999_999).ToString(CultureInfo.InvariantCulture);
        await ExecuteSqlAsync(
            "UPDATE Orders SET AddressFullName = @name, AddressMobileNumber = @mobile WHERE Id = @id",
            ("@name", $"Nadia {token}"), ("@mobile", mobile), ("@id", target.OrderId));

        foreach (var term in new[] { target.OrderNumber, target.OrderNumber.ToLowerInvariant(), $"nadia {token}", mobile })
        {
            var html = await admin.GetHtmlAsync($"/admin/orders?q={Uri.EscapeDataString(term)}");
            Assert.True(Lists(html, target), $"'{term}' should find the order");
            Assert.False(Lists(html, other), $"'{term}' should not find another order");
        }

        var none = await admin.GetHtmlAsync($"/admin/orders?q=no-such-{token}");
        Assert.Equal(0, RowCount(none));
        Assert.Contains("data-empty=\"orders\"", none);

        // The search box keeps its text and the tabs keep the search.
        var narrowed = await admin.GetHtmlAsync($"/admin/orders?status=Pending&q={Uri.EscapeDataString(target.OrderNumber)}");
        Assert.Equal(target.OrderNumber, AdminBrowser.FieldValue(narrowed, "q"));
        Assert.Contains($"q={target.OrderNumber}", Decoded(narrowed));
        Assert.True(Lists(narrowed, target));
        var wrongTab = await admin.GetHtmlAsync($"/admin/orders?status=Shipped&q={Uri.EscapeDataString(target.OrderNumber)}");
        Assert.False(Lists(wrongTab, target));
    }

    [Fact]
    public async Task The_list_is_paged_twenty_at_a_time_newest_first_and_paging_keeps_the_filter()
    {
        var (admin, _) = await SignedInAdminAsync();
        var variantId = await NewVariantAsync(price: 100m, stock: 100);
        var placed = new List<PlacedOrder>();
        for (var index = 0; index < 21; index++)
        {
            placed.Add(await PlaceAsync(variantId));
        }

        var first = await admin.GetHtmlAsync("/admin/orders");
        var second = await admin.GetHtmlAsync("/admin/orders?page=2");

        Assert.Equal(20, RowCount(first));
        Assert.True(Lists(first, placed[^1]), "the newest order is on the first page");
        Assert.False(Lists(first, placed[0]), "the oldest of the 21 is beyond the first twenty");
        Assert.True(Lists(second, placed[0]));
        var total = int.Parse(Regex.Match(first, @"Showing 1-20 of (\d+)").Groups[1].Value, CultureInfo.InvariantCulture);
        Assert.True(total >= 21);
        Assert.Equal(Math.Min(20, total - 20), RowCount(second));

        // Every order here was placed for "Sara Ahmed": the pager's links keep the search.
        var filtered = await admin.GetHtmlAsync("/admin/orders?q=Sara%20Ahmed");
        Assert.Contains("q=Sara%20Ahmed&amp;page=2", filtered);
    }

    [Fact]
    public async Task Details_show_the_items_totals_discount_customer_address_and_history_of_the_order()
    {
        var (admin, _) = await SignedInAdminAsync();
        var api = await NewAdminAsync();
        var code = await CreateCouponAsync(api, "ORD" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), usageLimit: 5, percent: 10m);
        var variantId = await NewVariantAsync(price: 380m, stock: 30);
        var order = await PlaceAsync(variantId, quantity: 2, coupon: code);
        var sku = await ScalarAsync<string>("SELECT Sku FROM ProductVariants WHERE Id = @id", ("@id", variantId));
        var productName = await ScalarAsync<string>(
            "SELECT p.NameEn FROM Products p JOIN ProductVariants v ON v.ProductId = p.Id WHERE v.Id = @id", ("@id", variantId));
        var stored = await ReadOrderAsync(order.Buyer, order.OrderId);

        var html = await admin.GetHtmlAsync(DetailsPath(order));
        var text = Decoded(html);

        Assert.Contains(order.OrderNumber, text);
        Assert.Matches(@"data-pill=""status"">Pending</span>", html);
        Assert.Matches(@"data-pill=""payment"">Unpaid</span>", html);
        Assert.Contains(productName, text);
        Assert.Contains("منتج " + productName, text);
        Assert.Contains($"data-sku=\"{sku}\"", html);
        Assert.Contains("8g", text);
        Assert.Contains(Money(380m), text);
        Assert.Contains(Money(760m), text);
        Assert.Matches(@"<td class=""text-end"">2</td>", html);

        Assert.Contains($"data-total=\"subtotal\">{Money((decimal)stored["subtotal"]!)}", text);
        Assert.Contains($"data-total=\"discount\">−{Money((decimal)stored["discountAmount"]!)}", text);
        Assert.Contains(code, text);
        Assert.Contains($"data-total=\"delivery\">{Money((decimal)stored["deliveryFee"]!)}", text);
        Assert.Contains($"data-total=\"total\">{Money(order.Total)}", text);
        Assert.True((decimal)stored["discountAmount"]! > 0m);

        Assert.Contains("Sara Ahmed", text);
        Assert.Contains("buyer@example.com", text);
        Assert.Contains("01012345678", text);
        Assert.Contains("12 El-Nasr Street, Apt 4", text);
        Assert.Contains("Nasr City, Cairo", text);
        Assert.Contains("Call first", text);
        Assert.Matches(@"data-history-status=""Pending""", html);
        Assert.Contains($"href=\"/admin/orders/print/{order.OrderId}\"", html);
    }

    [Fact]
    public async Task Each_allowed_transition_through_the_page_changes_the_order_and_its_history_and_only_allowed_ones_are_offered()
    {
        var (admin, _) = await SignedInAdminAsync();
        var order = await PlaceAsync();

        var pending = await admin.GetHtmlAsync(DetailsPath(order));
        Assert.True(OffersStatus(pending, "Confirmed"));
        Assert.True(OffersStatus(pending, "Cancelled"));
        Assert.False(OffersStatus(pending, "Shipped"));
        Assert.False(OffersStatus(pending, "Delivered"));
        Assert.DoesNotContain("action=\"/admin/orders/collectpayment", pending);

        var confirmedPage = await FollowBackAsync(
            admin, order, await ChangeStatusAsync(admin, order, "Confirmed", "Checked with the customer"));
        Assert.Equal("Confirmed", await StatusOfAsync(order));
        Assert.Contains("is now Confirmed.", confirmedPage);
        Assert.Contains("Checked with the customer", confirmedPage);
        Assert.True(OffersStatus(confirmedPage, "Shipped"));
        Assert.True(OffersStatus(confirmedPage, "Cancelled"));
        Assert.False(OffersStatus(confirmedPage, "Confirmed"));

        var shippedPage = await FollowBackAsync(admin, order, await ChangeStatusAsync(admin, order, "Shipped"));
        Assert.Equal("Shipped", await StatusOfAsync(order));
        Assert.True(OffersStatus(shippedPage, "OutForDelivery"));
        Assert.False(OffersStatus(shippedPage, "Delivered"));
        Assert.False(OffersStatus(shippedPage, "Cancelled"));
        Assert.Contains("action=\"/admin/orders/collectpayment/", shippedPage);

        var outForDeliveryPage = await FollowBackAsync(
            admin, order, await ChangeStatusAsync(admin, order, "OutForDelivery"));
        Assert.Equal("OutForDelivery", await StatusOfAsync(order));
        Assert.True(OffersStatus(outForDeliveryPage, "Delivered"));
        Assert.False(OffersStatus(outForDeliveryPage, "Cancelled"));
        Assert.Contains("action=\"/admin/orders/collectpayment/", outForDeliveryPage);

        var deliveredPage = await FollowBackAsync(admin, order, await ChangeStatusAsync(admin, order, "Delivered"));
        Assert.Equal("Delivered", await StatusOfAsync(order));
        Assert.DoesNotContain("data-status-actions", deliveredPage);

        // The same history the customer sees through the API, in order, with the note the administrator typed.
        Assert.Equal(
            new[] { "Pending", "Confirmed", "Shipped", "OutForDelivery", "Delivered" },
            await HistoryOfAsync(order));
        Assert.Equal(5, Regex.Matches(deliveredPage, "data-history-status=").Count);
    }

    [Fact]
    public async Task A_line_whose_variant_has_run_out_of_stock_is_flagged_while_the_order_is_still_to_be_fulfilled()
    {
        var (admin, _) = await SignedInAdminAsync();
        var variantId = await NewVariantAsync(price: 380m, stock: 2);
        var order = await PlaceAsync(variantId, quantity: 2);
        Assert.Equal(0, await StockOfAsync(variantId));

        Assert.Contains("data-out-of-stock", await admin.GetHtmlAsync(DetailsPath(order)));

        await SetStockAsync(variantId, 5);
        Assert.DoesNotContain("data-out-of-stock", await admin.GetHtmlAsync(DetailsPath(order)));

        // Once the order has left the shelf the flag is noise.
        await SetStockAsync(variantId, 0);
        await MoveAsync(admin, order, "Confirmed", "Shipped");
        Assert.DoesNotContain("data-out-of-stock", await admin.GetHtmlAsync(DetailsPath(order)));
    }

    [Fact]
    public async Task A_transition_the_machine_forbids_is_refused_with_a_message_when_forged_and_changes_nothing()
    {
        var (admin, _) = await SignedInAdminAsync();
        var order = await PlaceAsync();

        // Pending cannot jump to Shipped or Delivered, and a nonsense status is not accepted either.
        foreach (var forged in new[] { "Shipped", "OutForDelivery", "Delivered", "Nonsense" })
        {
            var page = await FollowBackAsync(admin, order, await ChangeStatusAsync(admin, order, forged));
            Assert.Contains("flash-danger", page);
            Assert.Equal("Pending", await StatusOfAsync(order));
        }

        var shipped = Decoded(await FollowBackAsync(admin, order, await ChangeStatusAsync(admin, order, "Shipped")));
        Assert.Contains("An order in 'Pending' cannot move to 'Shipped'.", shipped);

        await MoveAsync(admin, order, "Confirmed", "Shipped", "OutForDelivery", "Delivered");

        // Delivered is final: nothing leaves it, including a cancellation.
        foreach (var forged in new[] { "Cancelled", "Pending", "Shipped", "OutForDelivery" })
        {
            var page = Decoded(await FollowBackAsync(admin, order, await ChangeStatusAsync(admin, order, forged)));
            Assert.Contains("flash-danger", page);
            Assert.Contains("cannot", page);
            Assert.Equal("Delivered", await StatusOfAsync(order));
        }

        Assert.Equal(
            new[] { "Pending", "Confirmed", "Shipped", "OutForDelivery", "Delivered" },
            await HistoryOfAsync(order));
    }

    [Fact]
    public async Task Cancelling_through_the_page_returns_the_reserved_stock_and_keeps_the_coupon_use_as_the_rules_say()
    {
        var (admin, adminId) = await SignedInAdminAsync();
        var api = await NewAdminAsync();
        var code = await CreateCouponAsync(api, "ORD" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), usageLimit: 5, percent: 10m);
        var variantId = await NewVariantAsync(price: 380m, stock: 20);
        var ledgerStart = await LedgerHighWaterAsync(variantId);

        var order = await PlaceAsync(variantId, quantity: 3, coupon: code);
        Assert.Equal(17, await StockOfAsync(variantId));
        Assert.Equal(1, await CouponUsageAsync(code));

        var page = await admin.GetHtmlAsync(DetailsPath(order));
        Assert.Matches(@"data-status-form=""Cancelled""[^>]*data-confirm=""[^""]*reserved stock returns to inventory", page);

        var after = Decoded(await FollowBackAsync(
            admin, order, await ChangeStatusAsync(admin, order, "Cancelled", "Customer rang to cancel")));

        Assert.Contains("was cancelled and its reserved stock returned to inventory.", after);
        Assert.Contains("Customer rang to cancel", after);
        Assert.Equal("Cancelled", await StatusOfAsync(order));
        Assert.Equal(20, await StockOfAsync(variantId));
        Assert.Equal(1, await CouponUsageAsync(code));
        Assert.True((bool)(await ReadOrderAsync(order.Buyer, order.OrderId))["stockRestored"]!);
        Assert.DoesNotContain("data-status-actions", after);

        var ledger = (await LedgerSinceAsync(variantId, ledgerStart)).Where(row => row.OrderId == order.OrderId).ToList();
        var restore = Assert.Single(ledger, row => row.Reason == "Order cancelled");
        Assert.Equal(3, restore.Delta);
        Assert.Equal(adminId, await ScalarAsync<string>(
            "SELECT ActorId FROM InventoryAdjustments WHERE Id = @id", ("@id", restore.Id)));

        // Posting the cancellation again (a double click, a stale tab) neither restores stock twice nor errors.
        var again = await FollowBackAsync(admin, order, await ChangeStatusAsync(admin, order, "Cancelled"));
        Assert.Contains("flash-", again);
        Assert.Equal(20, await StockOfAsync(variantId));
    }

    [Fact]
    public async Task Cash_collection_records_the_total_and_the_administrator_and_a_double_submit_is_harmless()
    {
        var (admin, adminId) = await SignedInAdminAsync();
        var order = await PlaceAsync(quantity: 2);

        var early = Decoded(await FollowBackAsync(admin, order, await CollectCashAsync(admin, order, order.Total.ToString("0.00", CultureInfo.InvariantCulture))));
        Assert.Contains("Cash is collected only after the order is shipped or out for delivery.", early);
        Assert.Equal("Unpaid", await PaymentOfAsync(order));

        await MoveAsync(admin, order, "Confirmed", "Shipped");
        var shipped = await admin.GetHtmlAsync(DetailsPath(order));
        Assert.Equal(order.Total.ToString("0.00", CultureInfo.InvariantCulture), AdminBrowser.FieldValue(shipped, "Amount"));

        var collected = Decoded(await FollowBackAsync(admin, order, await CollectCashAsync(admin, order, order.Total.ToString("0.00", CultureInfo.InvariantCulture))));

        Assert.Contains($"Cash on delivery of {Money(order.Total)} is recorded for order {order.OrderNumber}.", collected);
        Assert.Contains($"data-collected-amount>{Money(order.Total)}", collected);
        Assert.Contains("data-collected-by>Integration Tester", collected);
        Assert.DoesNotContain("action=\"/admin/orders/collectpayment/", collected);
        Assert.Equal("Collected", await PaymentOfAsync(order));
        Assert.Equal(order.Total, await ScalarAsync<decimal>("SELECT PaymentCollectedAmount FROM Orders WHERE Id = @id", ("@id", order.OrderId)));
        Assert.Equal(adminId, await ScalarAsync<string>("SELECT PaymentCollectedBy FROM Orders WHERE Id = @id", ("@id", order.OrderId)));
        var collectedAt = await ScalarAsync<DateTime>("SELECT PaymentCollectedAtUtc FROM Orders WHERE Id = @id", ("@id", order.OrderId));

        // The customer's own view agrees with the page.
        var customerView = await ReadOrderAsync(order.Buyer, order.OrderId);
        Assert.Equal("Collected", customerView["paymentStatus"]!.GetValue<string>());

        // The second post of the same amount is the same outcome, not an error, and the record is untouched.
        var replay = Decoded(await FollowBackAsync(admin, order, await CollectCashAsync(admin, order, order.Total.ToString("0.00", CultureInfo.InvariantCulture))));
        Assert.Contains("is recorded for order", replay);
        Assert.DoesNotContain("flash-danger", replay);
        Assert.Equal(collectedAt, await ScalarAsync<DateTime>("SELECT PaymentCollectedAtUtc FROM Orders WHERE Id = @id", ("@id", order.OrderId)));
        Assert.Equal(adminId, await ScalarAsync<string>("SELECT PaymentCollectedBy FROM Orders WHERE Id = @id", ("@id", order.OrderId)));

        // A different amount after collection is refused and does not overwrite what was recorded.
        var conflict = Decoded(await FollowBackAsync(admin, order, await CollectCashAsync(admin, order, "1.00")));
        Assert.Contains("Payment was already collected with a different amount.", conflict);
        Assert.Equal(order.Total, await ScalarAsync<decimal>("SELECT PaymentCollectedAmount FROM Orders WHERE Id = @id", ("@id", order.OrderId)));

        // Delivering a collected order is still fine, and the payment stays.
        await MoveAsync(admin, order, "OutForDelivery", "Delivered");
        Assert.Equal("Collected", await PaymentOfAsync(order));
    }

    [Fact]
    public async Task A_collected_amount_that_differs_from_the_total_or_is_not_a_number_is_refused_and_nothing_is_recorded()
    {
        var (admin, _) = await SignedInAdminAsync();
        var order = await PlaceAsync(quantity: 2);
        await MoveAsync(admin, order, "Confirmed", "Shipped");

        foreach (var (amount, message) in new[]
                 {
                     ((order.Total - 1m).ToString("0.00", CultureInfo.InvariantCulture), "must equal the order total"),
                     ((order.Total + 50m).ToString("0.00", CultureInfo.InvariantCulture), "must equal the order total"),
                     ("0", "must equal the order total"),
                     ("-" + order.Total.ToString("0.00", CultureInfo.InvariantCulture), "must equal the order total"),
                     ("lots", "not valid"),
                     (string.Empty, "Enter the amount collected.")
                 })
        {
            var page = Decoded(await FollowBackAsync(admin, order, await CollectCashAsync(admin, order, amount)));
            Assert.Contains("flash-danger", page);
            Assert.Contains(message, page);
            Assert.Equal("Unpaid", await PaymentOfAsync(order));
        }

        Assert.Equal(0, await ScalarAsync<int>(
            "SELECT COUNT(*) FROM Orders WHERE Id = @id AND PaymentCollectedAmount IS NOT NULL", ("@id", order.OrderId)));
    }

    [Fact]
    public async Task Cancelling_an_order_whose_cash_was_collected_is_refused_with_the_rules_message_and_not_offered()
    {
        var (admin, _) = await SignedInAdminAsync();
        var order = await PlaceAsync();
        await MoveAsync(admin, order, "Confirmed");
        // Cash normally comes after shipping; this state (collected while still Confirmed) is the one where only the
        // payment rule, not the status machine, stands in the way of a cancellation.
        await ExecuteSqlAsync(
            """
            UPDATE Orders SET PaymentStatus = 'Collected', PaymentCollectedAmount = Total,
                   PaymentCollectedAtUtc = SYSUTCDATETIME(), PaymentCollectedBy = @by
            WHERE Id = @id
            """,
            ("@by", "someone"), ("@id", order.OrderId));
        var stock = await StockOfAsync(await ScalarAsync<string>("SELECT VariantId FROM OrderItems WHERE OrderId = @id", ("@id", order.OrderId)));

        var page = await admin.GetHtmlAsync(DetailsPath(order));
        Assert.False(OffersStatus(page, "Cancelled"));
        Assert.True(OffersStatus(page, "Shipped"));

        var refused = Decoded(await FollowBackAsync(admin, order, await ChangeStatusAsync(admin, order, "Cancelled")));

        Assert.Contains("Payment has already been collected for this order.", refused);
        Assert.Equal("Confirmed", await StatusOfAsync(order));
        Assert.Equal(stock, await StockOfAsync(await ScalarAsync<string>("SELECT VariantId FROM OrderItems WHERE OrderId = @id", ("@id", order.OrderId))));
    }

    [Fact]
    public async Task A_note_that_is_too_long_for_the_history_is_refused_before_anything_changes()
    {
        var (admin, _) = await SignedInAdminAsync();
        var order = await PlaceAsync();

        var page = Decoded(await FollowBackAsync(admin, order, await ChangeStatusAsync(admin, order, "Confirmed", new string('x', 501))));

        Assert.Contains("A note is at most 500 characters.", page);
        Assert.Equal("Pending", await StatusOfAsync(order));
        Assert.Equal(new[] { "Pending" }, await HistoryOfAsync(order));
    }

    [Fact]
    public async Task The_print_page_is_a_clean_slip_without_the_administration_chrome()
    {
        var (admin, _) = await SignedInAdminAsync();
        var variantId = await NewVariantAsync(price: 380m, stock: 30);
        var order = await PlaceAsync(variantId, quantity: 2);
        var sku = await ScalarAsync<string>("SELECT Sku FROM ProductVariants WHERE Id = @id", ("@id", variantId));
        var productName = await ScalarAsync<string>(
            "SELECT p.NameEn FROM Products p JOIN ProductVariants v ON v.ProductId = p.Id WHERE v.Id = @id", ("@id", variantId));

        var html = await admin.GetHtmlAsync($"/admin/orders/print/{order.OrderId}");
        var text = Decoded(html);

        Assert.Contains($"data-slip=\"{order.OrderNumber}\"", html);
        Assert.Contains(productName, text);
        Assert.Contains(sku, text);
        Assert.Contains("Sara Ahmed", text);
        Assert.Contains("01012345678", text);
        Assert.Contains("12 El-Nasr Street, Apt 4", text);
        Assert.Contains("Call first", text);
        Assert.Contains(Money(order.Total), text);
        Assert.Contains($"collect {Money(order.Total)} from the customer", text);

        // No menu, no top bar, no sign-out form, no page header from the admin layout.
        Assert.DoesNotContain("admin-sidebar", html);
        Assert.DoesNotContain("admin-nav", html);
        Assert.DoesNotContain("admin-topbar", html);
        Assert.DoesNotContain("/admin/account/logout", html);

        // The Print button is wired by the page script through a data attribute, not inline code.
        Assert.Matches(@"<button[^>]*\sdata-print[\s>]", html);

        Assert.Matches(@"<script[^>]*src=""[^""]*js/pages/orders\.js""", html);

        // Once the cash is in, the slip says so instead of asking for it.
        await MoveAsync(admin, order, "Confirmed", "Shipped");
        await CollectCashAsync(admin, order, order.Total.ToString("0.00", CultureInfo.InvariantCulture));
        var paid = Decoded(await admin.GetHtmlAsync($"/admin/orders/print/{order.OrderId}"));
        Assert.Contains($"Paid: {Money(order.Total)} collected", paid);
        Assert.DoesNotContain("from the customer", paid);
    }

    [Fact]
    public async Task Only_a_post_changes_an_order_and_an_unknown_order_is_a_404_page()
    {
        var (admin, _) = await SignedInAdminAsync();
        var order = await PlaceAsync();

        // A link, an image tag or a prefetch can issue a GET from any page: it must not be able to move an order.
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/admin/orders/changestatus/{order.OrderId}?status=Confirmed")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/admin/orders/collectpayment/{order.OrderId}?amount={order.Total}")).StatusCode);
        Assert.Equal("Pending", await StatusOfAsync(order));
        Assert.Equal("Unpaid", await PaymentOfAsync(order));

        const string missing = "no-such-order";
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/admin/orders/details/{missing}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/admin/orders/print/{missing}")).StatusCode);
        var status = await admin.PostFormAsync(
            $"/admin/orders/changestatus/{missing}", new { Status = "Confirmed", Note = "" }, tokenPage: DetailsPath(order));
        Assert.Equal(HttpStatusCode.NotFound, status.StatusCode);
        var cash = await admin.PostFormAsync(
            $"/admin/orders/collectpayment/{missing}", new { Amount = "10.00" }, tokenPage: DetailsPath(order));
        Assert.Equal(HttpStatusCode.NotFound, cash.StatusCode);
    }

    [Fact]
    public async Task A_post_without_the_antiforgery_token_is_refused()
    {
        var (admin, _) = await SignedInAdminAsync();
        var order = await PlaceAsync();

        var response = await admin.Client.PostAsync(
            $"/admin/orders/changestatus/{order.OrderId}",
            new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("Status", "Confirmed") }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Pending", await StatusOfAsync(order));
    }

    [Fact]
    public async Task The_pages_are_free_of_inline_script_and_external_code()
    {
        var (admin, _) = await SignedInAdminAsync();
        var order = await PlaceAsync();

        HtmlAssert.CspClean(await admin.GetHtmlAsync("/admin/orders"), "/admin/orders");
        HtmlAssert.CspClean(await admin.GetHtmlAsync(DetailsPath(order)), DetailsPath(order));
        HtmlAssert.CspClean(await admin.GetHtmlAsync($"/admin/orders/print/{order.OrderId}"), "print");

        // The details page with every kind of form on it (status buttons and the cash form).
        await MoveAsync(admin, order, "Confirmed", "Shipped");
        HtmlAssert.CspClean(await admin.GetHtmlAsync(DetailsPath(order)), DetailsPath(order) + " (shipped)");
    }
}
