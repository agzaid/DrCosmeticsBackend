using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LumaBeauty.Api.Areas.Admin.Infrastructure;
using LumaBeauty.IntegrationTests.Infrastructure;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// The business report pages. Each test arranges its own orders through the API, moves them to a date window no other
/// test (and no seeded order) uses, and compares what the page shows with sums computed by SQL over fixed UTC bounds,
/// so a mistake in the page's own arithmetic, grouping or time-zone handling cannot agree with itself.
/// </summary>
public sealed class AdminReportTests : AdminAreaTestBase
{
    public AdminReportTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    // ---------------------------------------------------------------- arrangement

    private static string NewCode() => "RPT" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();

    /// <summary>The report's own day boundaries are the shop's: Cairo is UTC+2 in winter and UTC+3 in summer.</summary>
    private static void RequireCairoTimeZone()
    {
        var zone = AdminFormat.StoreTimeZone;
        Assert.True(
            zone.GetUtcOffset(new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc)) == TimeSpan.FromHours(2)
            && zone.GetUtcOffset(new DateTime(2026, 7, 15, 12, 0, 0, DateTimeKind.Utc)) == TimeSpan.FromHours(3),
            "These tests need the store time zone (Africa/Cairo with daylight saving) to be available on this machine.");
    }

    /// <summary>Moves an order, and the coupon redemption it made, to a moment (UTC, ISO 8601 without zone).</summary>
    private Task PlaceAtAsync(string orderId, string utc) =>
        ExecuteSqlAsync(
            "UPDATE Orders SET CreatedAtUtc = CONVERT(datetime2, @t, 126) WHERE Id = @id; "
            + "UPDATE DiscountRedemptions SET RedeemedAtUtc = CONVERT(datetime2, @t, 126) WHERE OrderId = @id",
            ("@t", utc),
            ("@id", orderId));

    private async Task<PlacedOrder> OrderAtAsync(string utc, (string VariantId, int Quantity)[] items, string? coupon = null)
    {
        var placed = await PlaceOrderAsync(items, coupon);
        await PlaceAtAsync(placed.OrderId, utc);
        return placed;
    }

    private async Task CancelAsync(ApiSession admin, PlacedOrder order)
    {
        var response = await PatchStatusAsync(admin, order.OrderId, "Cancelled");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private sealed record NewProduct(string Id, string NameEn, string NameAr, string[] VariantIds, string[] Skus);

    private async Task<NewProduct> NewProductAsync(
        ApiSession admin,
        string nameEn,
        string nameAr,
        decimal price,
        string category = "makeup",
        string brand = "Luma Signature",
        string status = "published",
        params (int Stock, bool Active)[] variants)
    {
        if (variants.Length == 0)
        {
            variants = new[] { (50, true) };
        }

        // One price per product: every variant is saved at the product's price, so the payload carries it on each.
        var payloads = variants
            .Select(variant => VariantPayload(null, UniqueSku(), price, variant.Stock, variant.Active))
            .ToArray();
        var response = await admin.SendAsync(
            HttpMethod.Post,
            "/api/v1/admin/products",
            await ProductPayloadAsync(nameEn, nameAr, price, payloads, brand, category, status));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var product = (await ApiSession.ReadJsonAsync(response))["product"]!;
        var stored = product["variants"]!.AsArray();
        return new NewProduct(
            product["id"]!.GetValue<string>(),
            nameEn,
            nameAr,
            stored.Select(variant => variant!["id"]!.GetValue<string>()).ToArray(),
            stored.Select(variant => variant!["sku"]!.GetValue<string>()).ToArray());
    }

    private async Task<NewProduct> NewProductAsync(
        ApiSession admin, string prefix, decimal price, int stock = 100, string category = "makeup", string brand = "Luma Signature")
    {
        var nameEn = UniqueName(prefix);
        return await NewProductAsync(admin, nameEn, "منتج " + nameEn, price, category, brand, "published", (stock, true));
    }

    // ---------------------------------------------------------------- SQL truth

    private sealed record Truth(
        int Orders, int Units, decimal Gross, decimal Discounts, decimal Delivery, decimal Value, int Cancelled, decimal CancelledValue, decimal Cash);

    /// <summary>The figures of the orders placed in [from, to) (UTC), summed by the database.</summary>
    private async Task<Truth> TruthAsync(string fromUtc, string toUtc)
    {
        const string window = "o.CreatedAtUtc >= CONVERT(datetime2, @a, 126) AND o.CreatedAtUtc < CONVERT(datetime2, @b, 126)";
        var args = new (string, object)[] { ("@a", fromUtc), ("@b", toUtc) };

        Task<T> Sum<T>(string expression, string extra) =>
            ScalarAsync<T>($"SELECT {expression} FROM Orders o WHERE {window} AND {extra}", args);

        return new Truth(
            await Sum<int>("COUNT(*)", "o.Status <> 'Cancelled'"),
            await ScalarAsync<int>(
                $"SELECT COALESCE(SUM(i.Quantity), 0) FROM OrderItems i JOIN Orders o ON o.Id = i.OrderId WHERE {window} AND o.Status <> 'Cancelled'",
                args),
            await Sum<decimal>("COALESCE(SUM(o.Subtotal), 0)", "o.Status <> 'Cancelled'"),
            await Sum<decimal>("COALESCE(SUM(o.DiscountAmount), 0)", "o.Status <> 'Cancelled'"),
            await Sum<decimal>("COALESCE(SUM(o.DeliveryFee), 0)", "o.Status <> 'Cancelled'"),
            await Sum<decimal>("COALESCE(SUM(o.Total), 0)", "o.Status <> 'Cancelled'"),
            await Sum<int>("COUNT(*)", "o.Status = 'Cancelled'"),
            await Sum<decimal>("COALESCE(SUM(o.Total), 0)", "o.Status = 'Cancelled'"),
            await Sum<decimal>("COALESCE(SUM(o.PaymentCollectedAmount), 0)", "o.PaymentStatus = 'Collected'"));
    }

    // ---------------------------------------------------------------- reading the pages

    private static string Metric(string html, string key)
    {
        var match = Regex.Match(
            html,
            $"data-metric=\"{Regex.Escape(key)}\">\\s*<div class=\"metric-label\">[^<]*</div>\\s*<div class=\"metric-value money\">([^<]*)</div>");
        Assert.True(match.Success, $"metric '{key}' is not on the page");
        return WebUtility.HtmlDecode(match.Groups[1].Value).Trim();
    }

    private static decimal Money(string text) =>
        decimal.Parse(text.Replace(" EGP", string.Empty).Replace(",", string.Empty), CultureInfo.InvariantCulture);

    private static string Money(decimal value) => value.ToString("N2", CultureInfo.InvariantCulture) + " EGP";

    private static string TableRow(string html, string attribute, string value)
    {
        var match = Regex.Match(
            html, $"<tr[^>]*\\sdata-{attribute}=\"{Regex.Escape(value)}\"[^>]*>.*?</tr>", RegexOptions.Singleline);
        Assert.True(match.Success, $"no table row with data-{attribute}=\"{value}\"");
        return match.Value;
    }

    private static string Cell(string row, string column)
    {
        var match = Regex.Match(row, $"data-col=\"{Regex.Escape(column)}\"[^>]*>\\s*([^<]*?)\\s*<");
        Assert.True(match.Success, $"no cell '{column}' in {row}");
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    private static string[] Periods(string html) =>
        Regex.Matches(html, "<tr data-period=\"(\\d{4}-\\d{2}-\\d{2})\"").Select(match => match.Groups[1].Value).ToArray();

    private static int BarCount(string html) => Regex.Matches(html, "<rect class=\"chart-bar\"").Count;

    private static string Sales(string from, string to, string group = "day") =>
        $"/admin/reports?from={from}&to={to}&group={group}";

    // ---------------------------------------------------------------- sales: figures

    [Fact]
    public async Task Sales_figures_equal_the_database_with_cancelled_orders_apart_and_the_range_ends_at_store_midnight()
    {
        RequireCairoTimeZone();
        var admin = await NewAdminAsync();
        var browser = await NewAdminBrowserAsync();
        var a = await NewVariantAsync(price: 100m);
        var b = await NewVariantAsync(price: 250m);
        var coupon = await CreateCouponAsync(admin, NewCode(), usageLimit: 10, percent: 10m);

        // March 2020 in Cairo (UTC+2): 2020-03-01 00:00 is 2020-02-29T22:00Z and 2020-04-01 00:00 is 2020-03-31T22:00Z.
        var withCoupon = await OrderAtAsync("2020-03-10T10:00:00", new[] { (a, 2), (b, 1) }, coupon);
        var plain = await OrderAtAsync("2020-03-10T21:30:00", new[] { (a, 1) });
        var cancelled = await OrderAtAsync("2020-03-11T09:00:00", new[] { (b, 3) });
        await CancelAsync(admin, cancelled);
        var collected = await OrderAtAsync("2020-03-31T21:59:59", new[] { (b, 1), (a, 1) });
        Assert.Equal(HttpStatusCode.OK, (await PatchStatusAsync(admin, collected.OrderId, "Confirmed")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PatchStatusAsync(admin, collected.OrderId, "Shipped")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CollectAsync(admin, collected.OrderId, collected.Total)).StatusCode);

        // One second outside the range on either side: they belong to 29 February and to 1 April.
        await OrderAtAsync("2020-02-29T21:59:59", new[] { (a, 1) });
        await OrderAtAsync("2020-03-31T22:00:00", new[] { (a, 1) });

        var html = await browser.GetHtmlAsync(Sales("2020-03-01", "2020-03-31"));
        var truth = await TruthAsync("2020-02-29T22:00:00", "2020-03-31T22:00:00");

        Assert.Equal(truth.Orders.ToString(), Metric(html, "orders"));
        Assert.Equal(truth.Units.ToString(), Metric(html, "units"));
        Assert.Equal(Money(truth.Gross), Metric(html, "gross-sales"));
        Assert.Equal(Money(truth.Discounts), Metric(html, "discounts"));
        Assert.Equal(Money(truth.Delivery), Metric(html, "delivery-fees"));
        Assert.Equal(Money(truth.Value), Metric(html, "order-value"));
        Assert.Equal(Money(Math.Round(truth.Value / truth.Orders, 2, MidpointRounding.AwayFromZero)), Metric(html, "average-order-value"));
        Assert.Equal($"{truth.Cancelled} ({Money(truth.CancelledValue)})", Metric(html, "cancelled"));
        Assert.Equal(Money(truth.Cash), Metric(html, "cash-collected"));

        // What the SQL says is what the orders were made of: three orders count, one cancelled stays apart,
        // 6 units (3 + 1 + 2), 10% of 450 given away, and only the shipped-and-collected order's cash.
        Assert.Equal(3, truth.Orders);
        Assert.Equal(6, truth.Units);
        Assert.Equal(900m, truth.Gross);
        Assert.Equal(45m, truth.Discounts);
        Assert.Equal(1, truth.Cancelled);
        Assert.Equal(cancelled.Total, truth.CancelledValue);
        Assert.Equal(collected.Total, truth.Cash);
        Assert.Equal(withCoupon.Total + plain.Total + collected.Total, truth.Value);

        // The footnote defines every figure.
        var notes = Regex.Match(html, "data-notes=\"sales\">.*?</dl>", RegexOptions.Singleline).Value;
        foreach (var term in new[]
                 {
                     "Orders", "Units sold", "Gross sales", "Discounts", "Delivery fees", "Order value", "Average order value",
                     "Cancelled orders", "Cash collected"
                 })
        {
            Assert.Contains($"<dt>{term}</dt>", notes);
        }
    }

    [Fact]
    public async Task The_table_rows_and_totals_match_the_database_day_by_day()
    {
        RequireCairoTimeZone();
        var browser = await NewAdminBrowserAsync();
        var variant = await NewVariantAsync(price: 120m);
        await OrderAtAsync("2019-05-06T08:00:00", new[] { (variant, 2) });
        await OrderAtAsync("2019-05-06T12:00:00", new[] { (variant, 1) });
        await OrderAtAsync("2019-05-08T12:00:00", new[] { (variant, 4) });

        var html = await browser.GetHtmlAsync(Sales("2019-05-05", "2019-05-09"));

        Assert.Equal(
            new[] { "2019-05-05", "2019-05-06", "2019-05-07", "2019-05-08", "2019-05-09" },
            Periods(html));

        // 2019-05-06 in Cairo (UTC+2, daylight saving was not in force) is [05-05T22:00Z, 05-06T22:00Z).
        var truth = await TruthAsync("2019-05-05T22:00:00", "2019-05-06T22:00:00");
        var row = TableRow(html, "period", "2019-05-06");
        Assert.Equal("2", Cell(row, "orders"));
        Assert.Equal("3", Cell(row, "units"));
        Assert.Equal(Money(truth.Value), Cell(row, "order-value"));
        Assert.Equal(Money(truth.Delivery), Cell(row, "delivery-fees"));
        Assert.Equal(Money(truth.Discounts), Cell(row, "discounts"));

        // A day with no orders is a row of zeros, not a gap.
        var empty = TableRow(html, "period", "2019-05-07");
        Assert.Equal("0", Cell(empty, "orders"));
        Assert.Equal(Money(0m), Cell(empty, "order-value"));

        var total = TableRow(html, "period", "total");
        var all = await TruthAsync("2019-05-04T22:00:00", "2019-05-09T22:00:00");
        Assert.Equal("3", Cell(total, "orders"));
        Assert.Equal("7", Cell(total, "units"));
        Assert.Equal(Money(all.Value), Cell(total, "order-value"));
    }

    // ---------------------------------------------------------------- sales: grouping

    [Fact]
    public async Task Orders_are_grouped_by_day_week_and_month_of_the_store_calendar()
    {
        RequireCairoTimeZone();
        var browser = await NewAdminBrowserAsync();
        var variant = await NewVariantAsync(price: 100m);

        // Monday 2021-02-22 to Sunday 2021-04-04: six Monday-to-Sunday weeks, UTC+2 throughout.
        await OrderAtAsync("2021-02-24T10:00:00", new[] { (variant, 1) });  // Wed, week 1, February
        await OrderAtAsync("2021-03-01T09:00:00", new[] { (variant, 1) });  // Mon, week 2, March
        await OrderAtAsync("2021-03-03T09:00:00", new[] { (variant, 2) });  // Wed, week 2, March
        await OrderAtAsync("2021-03-31T20:00:00", new[] { (variant, 1) });  // 22:00 on 31 March: week 6, March
        await OrderAtAsync("2021-03-31T22:30:00", new[] { (variant, 1) });  // 00:30 on 1 April: week 6, April

        var days = await browser.GetHtmlAsync(Sales("2021-02-22", "2021-04-04", "day"));
        Assert.Equal(42, Periods(days).Length);
        Assert.Equal(42, BarCount(days));
        Assert.Equal("1", Cell(TableRow(days, "period", "2021-03-01"), "orders"));
        Assert.Equal("1", Cell(TableRow(days, "period", "2021-04-01"), "orders"));
        Assert.Equal("1", Cell(TableRow(days, "period", "2021-03-31"), "orders"));

        var weeks = await browser.GetHtmlAsync(Sales("2021-02-22", "2021-04-04", "week"));
        Assert.Equal(
            new[] { "2021-02-22", "2021-03-01", "2021-03-08", "2021-03-15", "2021-03-22", "2021-03-29" },
            Periods(weeks));
        Assert.Equal(6, BarCount(weeks));
        Assert.Equal("1", Cell(TableRow(weeks, "period", "2021-02-22"), "orders"));
        Assert.Equal("2", Cell(TableRow(weeks, "period", "2021-03-01"), "orders"));
        Assert.Equal("3", Cell(TableRow(weeks, "period", "2021-03-01"), "units"));
        Assert.Equal("2", Cell(TableRow(weeks, "period", "2021-03-29"), "orders"));
        Assert.Contains("01 Mar \u2013 07 Mar 2021", WebUtility.HtmlDecode(weeks));

        var months = await browser.GetHtmlAsync(Sales("2021-02-22", "2021-04-04", "month"));
        Assert.Equal(new[] { "2021-02-22", "2021-03-01", "2021-04-01" }, Periods(months));
        Assert.Equal(3, BarCount(months));
        Assert.Contains("Mar 2021", months);

        // Each month's order value is what the database holds between that month's local midnights.
        var february = await TruthAsync("2021-02-21T22:00:00", "2021-02-28T22:00:00");
        var march = await TruthAsync("2021-02-28T22:00:00", "2021-03-31T22:00:00");
        var april = await TruthAsync("2021-03-31T22:00:00", "2021-04-04T22:00:00");
        Assert.Equal(Money(february.Value), Cell(TableRow(months, "period", "2021-02-22"), "order-value"));
        Assert.Equal(Money(march.Value), Cell(TableRow(months, "period", "2021-03-01"), "order-value"));
        Assert.Equal(Money(april.Value), Cell(TableRow(months, "period", "2021-04-01"), "order-value"));
        Assert.Equal("3", Cell(TableRow(months, "period", "2021-03-01"), "orders"));
        Assert.Equal("1", Cell(TableRow(months, "period", "2021-04-01"), "orders"));
    }

    // ---------------------------------------------------------------- sales: store time zone

    [Fact]
    public async Task A_day_starts_at_store_midnight_not_utc_midnight()
    {
        RequireCairoTimeZone();
        var browser = await NewAdminBrowserAsync();
        var variant = await NewVariantAsync(price: 100m);

        // 2019-01-15 00:00 in Cairo is 2019-01-14T22:00Z.
        var before = await OrderAtAsync("2019-01-14T21:59:59", new[] { (variant, 1) });
        var after = await OrderAtAsync("2019-01-14T22:00:00", new[] { (variant, 2) });

        var both = await browser.GetHtmlAsync(Sales("2019-01-14", "2019-01-15"));
        Assert.Equal("1", Cell(TableRow(both, "period", "2019-01-14"), "orders"));
        Assert.Equal("1", Cell(TableRow(both, "period", "2019-01-14"), "units"));
        Assert.Equal(Money(before.Total), Cell(TableRow(both, "period", "2019-01-14"), "order-value"));
        Assert.Equal("1", Cell(TableRow(both, "period", "2019-01-15"), "orders"));
        Assert.Equal("2", Cell(TableRow(both, "period", "2019-01-15"), "units"));
        Assert.Equal(Money(after.Total), Cell(TableRow(both, "period", "2019-01-15"), "order-value"));

        // A range of the 15th alone starts at the first second after the other order and excludes it.
        var onlyFifteenth = await browser.GetHtmlAsync(Sales("2019-01-15", "2019-01-15"));
        Assert.Equal("1", Metric(onlyFifteenth, "orders"));
        Assert.Equal(Money(after.Total), Metric(onlyFifteenth, "order-value"));
    }

    [Fact]
    public async Task Days_follow_the_daylight_saving_change_in_both_directions()
    {
        RequireCairoTimeZone();
        var browser = await NewAdminBrowserAsync();
        var variant = await NewVariantAsync(price: 100m, stock: 100);

        // Spring forward: on Friday 2026-04-24 the clocks jump from 00:00 to 01:00, so there is no local midnight,
        // the day is 23 hours long ([04-23T22:00Z, 04-24T21:00Z)) and the offset changes inside the range.
        foreach (var moment in new[]
                 {
                     "2026-04-23T21:59:59", "2026-04-23T22:00:00", "2026-04-24T20:59:59", "2026-04-24T21:00:00"
                 })
        {
            await OrderAtAsync(moment, new[] { (variant, 1) });
        }

        // Starting the range on the day that has no midnight works, and keeps exactly that day's orders.
        var gapDay = await browser.GetHtmlAsync(Sales("2026-04-24", "2026-04-24"));
        var gapTruth = await TruthAsync("2026-04-23T22:00:00", "2026-04-24T21:00:00");
        Assert.Equal(2, gapTruth.Orders);
        Assert.Equal("2", Metric(gapDay, "orders"));
        Assert.Equal(Money(gapTruth.Value), Metric(gapDay, "order-value"));

        var spring = await browser.GetHtmlAsync(Sales("2026-04-22", "2026-04-26"));
        foreach (var (day, from, to) in new[]
                 {
                     ("2026-04-23", "2026-04-22T22:00:00", "2026-04-23T22:00:00"),
                     ("2026-04-24", "2026-04-23T22:00:00", "2026-04-24T21:00:00"),
                     ("2026-04-25", "2026-04-24T21:00:00", "2026-04-25T21:00:00")
                 })
        {
            var truth = await TruthAsync(from, to);
            Assert.Equal(truth.Orders.ToString(), Cell(TableRow(spring, "period", day), "orders"));
            Assert.Equal(Money(truth.Value), Cell(TableRow(spring, "period", day), "order-value"));
        }

        // Fall back: Thursday 2026-10-29 ends at 24:00, the last hour is lived twice, so the day is 25 hours long
        // ([10-28T21:00Z, 10-29T22:00Z)) and its last order is at 23:30 by the second pass of the clock.
        foreach (var moment in new[]
                 {
                     "2026-10-28T20:59:59", "2026-10-28T21:00:00", "2026-10-29T20:59:59", "2026-10-29T21:30:00",
                     "2026-10-29T21:59:59", "2026-10-29T22:00:00"
                 })
        {
            await OrderAtAsync(moment, new[] { (variant, 1) });
        }

        var autumn = await browser.GetHtmlAsync(Sales("2026-10-27", "2026-10-31"));
        foreach (var (day, from, to) in new[]
                 {
                     ("2026-10-28", "2026-10-27T21:00:00", "2026-10-28T21:00:00"),
                     ("2026-10-29", "2026-10-28T21:00:00", "2026-10-29T22:00:00"),
                     ("2026-10-30", "2026-10-29T22:00:00", "2026-10-30T22:00:00")
                 })
        {
            var truth = await TruthAsync(from, to);
            Assert.Equal(truth.Orders.ToString(), Cell(TableRow(autumn, "period", day), "orders"));
            Assert.Equal(Money(truth.Value), Cell(TableRow(autumn, "period", day), "order-value"));
        }

        // The autumn day has the 25 hours: four of the six orders placed around the clock change fall on the 29th.
        Assert.True(int.Parse(Cell(TableRow(autumn, "period", "2026-10-29"), "orders")) >= 4);
    }

    // ---------------------------------------------------------------- sales: the range

    [Fact]
    public async Task Without_a_query_the_report_covers_the_last_30_days_and_the_presets_point_at_their_ranges()
    {
        var browser = await NewAdminBrowserAsync();
        var today = AdminFormat.ToStoreDate(DateTime.UtcNow);

        // An order placed right now is inside the default range, so the report has something to draw.
        await PlaceOrderAsync(new[] { (await NewVariantAsync(), 1) });

        var html = await browser.GetHtmlAsync("/admin/reports");

        Assert.Contains($"data-report-range=\"{today.AddDays(-29):yyyy-MM-dd} {today:yyyy-MM-dd}\"", html);
        Assert.Equal(30, Periods(html).Length);
        Assert.Equal($"{today.AddDays(-29):yyyy-MM-dd}", AdminBrowser.FieldValue(html, "from"));
        Assert.Equal($"{today:yyyy-MM-dd}", AdminBrowser.FieldValue(html, "to"));
        Assert.Matches("<input id=\"report-from\" type=\"date\"", html);

        var firstOfMonth = new DateOnly(today.Year, today.Month, 1);
        var expected = new (string Label, DateOnly From, DateOnly To)[]
        {
            ("Today", today, today),
            ("Last 7 days", today.AddDays(-6), today),
            ("Last 30 days", today.AddDays(-29), today),
            ("This month", firstOfMonth, today),
            ("Last month", firstOfMonth.AddMonths(-1), firstOfMonth.AddDays(-1))
        };

        var presets = Regex.Match(html, "<div class=\"report-presets\".*?</div>", RegexOptions.Singleline).Value;
        foreach (var (label, from, to) in expected)
        {
            var link = Regex.Match(presets, $"<a [^>]*href=\"([^\"]*)\"[^>]*>{Regex.Escape(label)}</a>");
            Assert.True(link.Success, $"preset '{label}' is missing");
            var href = WebUtility.HtmlDecode(link.Groups[1].Value);
            Assert.Contains($"from={from:yyyy-MM-dd}", href);
            Assert.Contains($"to={to:yyyy-MM-dd}", href);
        }

        // The link of the range being shown is marked as current.
        Assert.Matches("<a [^>]*aria-current=\"true\"[^>]*>Last 30 days</a>", presets);
    }

    [Fact]
    public async Task A_range_that_is_missing_reversed_malformed_or_too_long_is_explained_and_shows_no_figures()
    {
        var browser = await NewAdminBrowserAsync();

        async Task<string> Open(string query)
        {
            var response = await browser.GetAsync("/admin/reports?" + query);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var html = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("data-table=\"periods\"", html);
            Assert.DoesNotContain("data-metric=\"orders\"", html);
            return html;
        }

        var missing = await Open("from=&to=");
        Assert.Contains("Choose the first day of the range.", missing);
        Assert.Contains("Choose the last day of the range.", missing);

        var onlyFrom = await Open("from=2020-03-01&to=");
        Assert.Contains("Choose the last day of the range.", onlyFrom);
        Assert.DoesNotContain("Choose the first day", onlyFrom);
        Assert.Equal("2020-03-01", AdminBrowser.FieldValue(onlyFrom, "from"));

        var reversed = await Open("from=2020-03-10&to=2020-03-01");
        Assert.Contains("The last day cannot be before the first day.", reversed);
        Assert.Equal("2020-03-10", AdminBrowser.FieldValue(reversed, "from"));
        Assert.Equal("2020-03-01", AdminBrowser.FieldValue(reversed, "to"));

        var tooLong = await Open("from=2020-01-01&to=2021-01-01");
        Assert.Contains("The range can cover at most 366 days; this one covers 367.", tooLong);

        var malformed = await Open("from=not-a-date&to=2020-03-01");
        Assert.Contains("The first day is not a valid date", malformed);

        var badGroup = await Open("from=2020-03-01&to=2020-03-02&group=decade");
        Assert.Contains("Group the report by day, week or month.", badGroup);
    }

    [Fact]
    public async Task A_range_of_exactly_366_days_is_accepted()
    {
        var browser = await NewAdminBrowserAsync();

        var html = await browser.GetHtmlAsync(Sales("2020-01-01", "2020-12-31", "month"));

        Assert.Contains("366 day(s)", html);
        Assert.Equal(12, Periods(html).Length);
    }

    [Fact]
    public async Task What_was_typed_into_the_report_form_is_never_echoed_as_markup()
    {
        var browser = await NewAdminBrowserAsync();
        const string attack = "\"><script>alert(1)</script><svg/onload=alert(2)>";

        foreach (var query in new[]
                 {
                     $"/admin/reports?from={Uri.EscapeDataString(attack)}&to={Uri.EscapeDataString(attack)}&group={Uri.EscapeDataString(attack)}",
                     $"/admin/reports/products?from={Uri.EscapeDataString(attack)}&to=2020-01-01&category={Uri.EscapeDataString(attack)}&sort={Uri.EscapeDataString(attack)}",
                     $"/admin/reports/coupons?from=2020-01-01&to={Uri.EscapeDataString(attack)}",
                     $"/admin/reports/stock?category={Uri.EscapeDataString(attack)}&brand={Uri.EscapeDataString(attack)}"
                 })
        {
            var response = await browser.GetAsync(query);
            var html = await response.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.DoesNotContain("<script>alert(1)", html);
            Assert.DoesNotContain("<svg/onload", html);
            HtmlAssert.CspClean(html, query);
        }
    }

    // ---------------------------------------------------------------- sales: the chart

    [Fact]
    public async Task The_chart_has_one_bar_per_period_for_one_day_and_for_sixty()
    {
        RequireCairoTimeZone();
        var browser = await NewAdminBrowserAsync();
        var variant = await NewVariantAsync(price: 200m);
        await OrderAtAsync("2022-01-15T10:00:00", new[] { (variant, 1) });
        await OrderAtAsync("2022-02-10T10:00:00", new[] { (variant, 3) });

        var one = await browser.GetHtmlAsync(Sales("2022-01-15", "2022-01-15"));
        var sixty = await browser.GetHtmlAsync(Sales("2022-01-01", "2022-03-01"));

        Assert.Equal(1, BarCount(one));
        Assert.Equal(60, BarCount(sixty));
        Assert.Equal(60, Periods(sixty).Length);

        foreach (var (name, html) in new[] { ("one bar", one), ("sixty bars", sixty) })
        {
            var svg = Regex.Match(html, "<svg class=\"sales-chart\".*?</svg>", RegexOptions.Singleline).Value;
            Assert.NotEmpty(svg);

            // No scripts or handlers, and every coordinate is a plain number (nothing NaN, nothing exponential).
            Assert.DoesNotContain("<script", svg, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(" on", Regex.Replace(svg, "\"[^\"]*\"", string.Empty), StringComparison.OrdinalIgnoreCase);
            foreach (Match coordinate in Regex.Matches(svg, "\\s(?:x|y|x1|x2|y1|y2|width|height)=\"([^\"]*)\""))
            {
                Assert.Matches("^-?\\d+(\\.\\d+)?$", coordinate.Groups[1].Value);
            }

            // Bars stay inside the plot (viewBox 900 x 300) and are never wider than a readable bar.
            foreach (Match bar in Regex.Matches(svg, "<rect class=\"chart-bar\" x=\"([\\d.]+)\" y=\"([\\d.]+)\" width=\"([\\d.]+)\" height=\"([\\d.]+)\""))
            {
                var (x, y, width, height) = (
                    double.Parse(bar.Groups[1].Value, CultureInfo.InvariantCulture),
                    double.Parse(bar.Groups[2].Value, CultureInfo.InvariantCulture),
                    double.Parse(bar.Groups[3].Value, CultureInfo.InvariantCulture),
                    double.Parse(bar.Groups[4].Value, CultureInfo.InvariantCulture));
                Assert.True(x >= 64 && x + width <= 888 + 0.01, $"{name}: bar at x={x} width={width} leaves the plot");
                Assert.True(y >= 12 && y + height <= 266 + 0.01, $"{name}: bar at y={y} height={height} leaves the plot");
                Assert.InRange(width, 1, 56);
            }
        }

        // The tallest bar is the period with the most order value: 3 units on 10 February, not the 1 unit on 15 January.
        var heights = Regex.Matches(sixty, "<rect class=\"chart-bar\"[^>]*height=\"([\\d.]+)\"")
            .Select(match => double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)).ToArray();
        var rows = Periods(sixty);
        Assert.Equal(Array.IndexOf(rows, "2022-02-10"), Array.IndexOf(heights, heights.Max()));
        Assert.Equal(2, heights.Count(height => height > 0));
    }

    [Fact]
    public async Task A_range_without_orders_says_so_instead_of_drawing_an_empty_chart()
    {
        var browser = await NewAdminBrowserAsync();

        var html = await browser.GetHtmlAsync(Sales("2001-03-01", "2001-03-31"));

        Assert.Contains("data-empty=\"sales\"", html);
        Assert.DoesNotContain("<svg class=\"sales-chart\"", html);
        Assert.Equal(Money(0m), Metric(html, "order-value"));
    }

    // ---------------------------------------------------------------- products

    [Fact]
    public async Task Top_products_are_ranked_by_value_or_units_roll_variants_up_and_leave_out_cancelled_orders()
    {
        RequireCairoTimeZone();
        var admin = await NewAdminAsync();
        var browser = await NewAdminBrowserAsync();

        var cheap = await NewProductAsync(admin, "Bulk Mascara", 50m);                                      // makeup, many units
        var twoShades = await NewProductAsync(
            admin, UniqueName("Two Shade Lipstick"), "أحمر شفاه", 100m, "makeup", "Luma Signature", "published",
            (50, true), (50, true));                                                                      // makeup, 2 variants
        var serum = await NewProductAsync(admin, "Luxury Serum", 300m, category: "skincare", brand: "GlowLab Botanicals");

        await OrderAtAsync("2018-05-10T10:00:00", new[] { (cheap.VariantIds[0], 5), (twoShades.VariantIds[0], 1), (serum.VariantIds[0], 1) });
        await OrderAtAsync("2018-05-11T10:00:00", new[] { (cheap.VariantIds[0], 5), (twoShades.VariantIds[1], 2), (serum.VariantIds[0], 1) });
        var cancelled = await OrderAtAsync("2018-05-12T10:00:00", new[] { (serum.VariantIds[0], 9) });
        await CancelAsync(admin, cancelled);

        var byValue = await browser.GetHtmlAsync("/admin/reports/products?from=2018-05-01&to=2018-05-31");
        var byUnits = await browser.GetHtmlAsync("/admin/reports/products?from=2018-05-01&to=2018-05-31&sort=units");

        string[] Order(string html) =>
            Regex.Matches(html, "<tr data-product=\"([^\"]+)\"").Select(match => match.Groups[1].Value).ToArray();

        // Order value: serum 600, mascara 500, lipsticks 100 + 200. Units: mascara 10, lipsticks 3, serum 2.
        Assert.Equal(new[] { serum.Id, cheap.Id, twoShades.Id }, Order(byValue));
        Assert.Equal(new[] { cheap.Id, twoShades.Id, serum.Id }, Order(byUnits));

        // Each row equals the database's own grouping of the order lines of non-cancelled orders in the window.
        foreach (var product in new[] { cheap, twoShades, serum })
        {
            var units = await ScalarAsync<int>(
                "SELECT COALESCE(SUM(i.Quantity), 0) FROM OrderItems i JOIN Orders o ON o.Id = i.OrderId "
                + "WHERE i.ProductId = @p AND o.Status <> 'Cancelled' AND o.CreatedAtUtc >= '2018-04-30T22:00:00' AND o.CreatedAtUtc < '2018-05-31T22:00:00'",
                ("@p", product.Id));
            var value = await ScalarAsync<decimal>(
                "SELECT COALESCE(SUM(i.UnitPrice * i.Quantity), 0) FROM OrderItems i JOIN Orders o ON o.Id = i.OrderId "
                + "WHERE i.ProductId = @p AND o.Status <> 'Cancelled' AND o.CreatedAtUtc >= '2018-04-30T22:00:00' AND o.CreatedAtUtc < '2018-05-31T22:00:00'",
                ("@p", product.Id));
            var row = TableRow(byValue, "product", product.Id);
            Assert.Equal(units.ToString(), Cell(row, "units"));
            Assert.Equal(Money(value), Cell(row, "order-value"));
        }

        Assert.Equal(10, int.Parse(Cell(TableRow(byValue, "product", cheap.Id), "units")));
        Assert.Equal(3, int.Parse(Cell(TableRow(byValue, "product", twoShades.Id), "units")));
        Assert.Equal(Money(300m), Cell(TableRow(byValue, "product", twoShades.Id), "order-value"));

        // Shares are of the matching products' total (1400): 600 / 1400 = 42.9%.
        Assert.Equal("42.9%", Cell(TableRow(byValue, "product", serum.Id), "share"));
        Assert.Equal("35.7%", Cell(TableRow(byValue, "product", cheap.Id), "share"));
        Assert.Equal("21.4%", Cell(TableRow(byValue, "product", twoShades.Id), "share"));

        // Both languages, the brand and the category are on the row.
        var serumRow = TableRow(byValue, "product", serum.Id);
        Assert.Contains(serum.NameEn, serumRow);
        Assert.Contains(serum.NameAr, WebUtility.HtmlDecode(serumRow));
        Assert.Contains("GlowLab Botanicals", serumRow);
        Assert.Contains("Skincare", serumRow);
        Assert.Contains("Makeup", TableRow(byValue, "product", cheap.Id));
    }

    [Fact]
    public async Task The_products_report_can_be_narrowed_to_a_category_or_a_brand_and_shares_follow_the_selection()
    {
        RequireCairoTimeZone();
        var admin = await NewAdminAsync();
        var browser = await NewAdminBrowserAsync();
        var lipstick = await NewProductAsync(admin, "Filter Lipstick", 100m);
        var serum = await NewProductAsync(admin, "Filter Serum", 300m, category: "skincare", brand: "GlowLab Botanicals");
        await OrderAtAsync("2017-09-10T10:00:00", new[] { (lipstick.VariantIds[0], 2), (serum.VariantIds[0], 1) });

        string[] Products(string html) =>
            Regex.Matches(html, "<tr data-product=\"([^\"]+)\"").Select(match => match.Groups[1].Value).ToArray();
        const string range = "from=2017-09-01&to=2017-09-30";

        var all = await browser.GetHtmlAsync($"/admin/reports/products?{range}");
        var skincare = await browser.GetHtmlAsync($"/admin/reports/products?{range}&category=skincare");
        var makeup = await browser.GetHtmlAsync($"/admin/reports/products?{range}&category=makeup");
        var glowlab = await browser.GetHtmlAsync($"/admin/reports/products?{range}&brand=glowlab");
        var none = await browser.GetHtmlAsync($"/admin/reports/products?{range}&category=skincare&brand=luma-signature");

        Assert.Equal(new[] { serum.Id, lipstick.Id }.OrderBy(id => id), Products(all).OrderBy(id => id));
        Assert.Equal(new[] { serum.Id }, Products(skincare));
        Assert.Equal(new[] { lipstick.Id }, Products(makeup));
        Assert.Equal(new[] { serum.Id }, Products(glowlab));
        Assert.Empty(Products(none));
        Assert.Contains("data-empty=\"products\"", none);

        // The selection's total is the filtered one, so a lone product is the whole of it.
        Assert.Equal("100.0%", Cell(TableRow(skincare, "product", serum.Id), "share"));
        Assert.Equal("60.0%", Cell(TableRow(all, "product", serum.Id), "share"));

        // The filters keep their value in the form, and the export link carries them.
        Assert.Matches("<option value=\"skincare\" selected", skincare);
        Assert.Contains("category=skincare", WebUtility.HtmlDecode(Regex.Match(skincare, "href=\"([^\"]*export/products[^\"]*)\"").Groups[1].Value));

        var unknown = await browser.GetHtmlAsync($"/admin/reports/products?{range}&category=no-such-category");
        Assert.Contains("That category does not exist.", unknown);
        Assert.DoesNotContain("data-table=\"products\"", unknown);
    }

    [Fact]
    public async Task The_products_page_shows_the_top_fifty_while_the_export_lists_every_product()
    {
        RequireCairoTimeZone();
        var admin = await NewAdminAsync();
        var browser = await NewAdminBrowserAsync();

        // Fifty-two products of one category and brand that only this test uses, sold in one order.
        var lines = new List<(string VariantId, int Quantity)>();
        var ids = new List<string>();
        for (var index = 0; index < 52; index++)
        {
            var product = await NewProductAsync(admin, $"Many {index:00}", 10m + index, category: "tools", brand: "Silk Artisans");
            ids.Add(product.Id);
            lines.Add((product.VariantIds[0], 1));
        }

        await OrderAtAsync("2016-11-10T10:00:00", lines.ToArray());
        const string query = "from=2016-11-01&to=2016-11-30&category=tools&brand=silk-artisans";

        var page = await browser.GetHtmlAsync($"/admin/reports/products?{query}");
        var rows = Regex.Matches(page, "<tr data-product=\"").Count;
        Assert.Equal(50, rows);
        Assert.Contains("52 product(s) sold", page);
        Assert.Contains("Showing the top 50", page);
        // The two cheapest products are the two that are cut.
        Assert.DoesNotContain($"data-product=\"{ids[0]}\"", page);
        Assert.DoesNotContain($"data-product=\"{ids[1]}\"", page);
        Assert.Contains($"data-product=\"{ids[51]}\"", page);

        var export = await browser.GetAsync($"/admin/reports/export/products?{query}");
        var csv = ParseCsv(Utf8WithoutBom(await export.Content.ReadAsByteArrayAsync()));
        Assert.Equal(53, csv.Count); // header + 52 products
    }

    // ---------------------------------------------------------------- coupons

    [Fact]
    public async Task The_coupon_report_counts_redemptions_in_the_range_and_matches_the_database()
    {
        RequireCairoTimeZone();
        var admin = await NewAdminAsync();
        var browser = await NewAdminBrowserAsync();
        var variant = await NewVariantAsync(price: 400m, stock: 100);
        var popular = await CreateCouponAsync(admin, NewCode(), usageLimit: 10, percent: 10m);
        var single = await CreateCouponAsync(admin, NewCode(), usageLimit: 1, percent: 20m);
        var outside = await CreateCouponAsync(admin, NewCode(), usageLimit: 10, percent: 5m);

        var first = await OrderAtAsync("2016-07-10T10:00:00", new[] { (variant, 1) }, popular);
        var second = await OrderAtAsync("2016-07-11T10:00:00", new[] { (variant, 2) }, popular);
        var third = await OrderAtAsync("2016-07-12T10:00:00", new[] { (variant, 1) }, popular);
        await OrderAtAsync("2016-07-13T10:00:00", new[] { (variant, 1) }, single);
        await OrderAtAsync("2016-09-13T10:00:00", new[] { (variant, 1) }, outside);
        await CancelAsync(admin, third);

        var html = await browser.GetHtmlAsync("/admin/reports/coupons?from=2016-07-01&to=2016-07-31");

        string[] Codes() => Regex.Matches(html, "<tr data-coupon=\"([^\"]+)\"").Select(match => match.Groups[1].Value).ToArray();

        // Most redeemed first; a coupon used only outside the range is not listed.
        Assert.Equal(new[] { popular, single }, Codes());

        foreach (var code in new[] { popular, single })
        {
            var row = TableRow(html, "coupon", code);
            var redemptions = await ScalarAsync<int>(
                "SELECT COUNT(*) FROM DiscountRedemptions WHERE Code = @c AND RedeemedAtUtc >= '2016-06-30T22:00:00' AND RedeemedAtUtc < '2016-07-31T22:00:00'",
                ("@c", code));
            var discount = await ScalarAsync<decimal>(
                "SELECT COALESCE(SUM(r.Amount), 0) FROM DiscountRedemptions r JOIN Orders o ON o.Id = r.OrderId "
                + "WHERE r.Code = @c AND o.Status <> 'Cancelled' AND r.RedeemedAtUtc >= '2016-06-30T22:00:00' AND r.RedeemedAtUtc < '2016-07-31T22:00:00'",
                ("@c", code));
            var average = await ScalarAsync<decimal>(
                "SELECT COALESCE(AVG(o.Total), 0) FROM DiscountRedemptions r JOIN Orders o ON o.Id = r.OrderId "
                + "WHERE r.Code = @c AND o.Status <> 'Cancelled' AND r.RedeemedAtUtc >= '2016-06-30T22:00:00' AND r.RedeemedAtUtc < '2016-07-31T22:00:00'",
                ("@c", code));

            Assert.Equal(redemptions.ToString(), Cell(row, "redemptions"));
            Assert.Equal(Money(discount), Cell(row, "discount"));
            Assert.Equal(Money(Math.Round(average, 2, MidpointRounding.AwayFromZero)), Cell(row, "average-order-value"));
        }

        // Three uses, one on a cancelled order (stays on record, no discount, not in the average); 10% of 400 and 800.
        var popularRow = TableRow(html, "coupon", popular);
        Assert.Equal("3", Cell(popularRow, "redemptions"));
        Assert.Contains("1 on cancelled orders", popularRow);
        Assert.Equal(Money(120m), Cell(popularRow, "discount"));
        Assert.Equal(Money((first.Total + second.Total) / 2), Cell(popularRow, "average-order-value"));
        Assert.Contains("data-state=\"Live\"", popularRow);

        // Its limit of one is reached by that one use: used up.
        Assert.Contains("data-state=\"UsedUp\"", TableRow(html, "coupon", single));
        Assert.Contains("1 / 1", TableRow(html, "coupon", single));
        Assert.Contains("4 redemption(s)", html);
    }

    // ---------------------------------------------------------------- stock

    [Fact]
    public async Task The_stock_report_matches_the_database_and_flags_low_and_out_of_stock_variants()
    {
        var admin = await NewAdminAsync();
        var browser = await NewAdminBrowserAsync();

        var mixed = await NewProductAsync(
            admin, UniqueName("Stock Mixed"), "مخزون مختلط", 50m, "makeup", "Luma Signature", "published",
            (3, true), (0, true), (7, true), (9, false));
        var archived = await NewProductAsync(
            admin, UniqueName("Stock Archived"), "مخزون مؤرشف", 500m, "makeup", "Luma Signature", "archived", (4, true));
        var healthy = await NewProductAsync(admin, "Stock Healthy", 15m, stock: 60, category: "skincare");

        var html = await browser.GetHtmlAsync("/admin/reports/stock");

        const string scope = "v.IsActive = 1 AND p.Status <> 'Archived'";
        var sums = await ScalarAsync<decimal>(
            $"SELECT COALESCE(SUM(v.Stock * v.Price), 0) FROM ProductVariants v JOIN Products p ON p.Id = v.ProductId WHERE {scope}");
        Assert.Equal(Money(sums), Metric(html, "stock-value"));
        Assert.Equal(
            (await ScalarAsync<int>($"SELECT COALESCE(SUM(v.Stock), 0) FROM ProductVariants v JOIN Products p ON p.Id = v.ProductId WHERE {scope}")).ToString(),
            Metric(html, "units"));
        Assert.Equal(
            (await ScalarAsync<int>($"SELECT COUNT(*) FROM ProductVariants v JOIN Products p ON p.Id = v.ProductId WHERE {scope}")).ToString(),
            Metric(html, "variants"));
        Assert.Equal(
            (await ScalarAsync<int>($"SELECT COUNT(DISTINCT p.Id) FROM ProductVariants v JOIN Products p ON p.Id = v.ProductId WHERE {scope}")).ToString(),
            Metric(html, "products"));
        Assert.Equal(
            (await ScalarAsync<int>($"SELECT COUNT(*) FROM ProductVariants v JOIN Products p ON p.Id = v.ProductId WHERE {scope} AND v.Stock BETWEEN 1 AND 5")).ToString(),
            Metric(html, "low-stock"));
        Assert.Equal(
            (await ScalarAsync<int>($"SELECT COUNT(*) FROM ProductVariants v JOIN Products p ON p.Id = v.ProductId WHERE {scope} AND v.Stock = 0")).ToString(),
            Metric(html, "out-of-stock"));

        // The product row: three switched-on variants, 3 + 0 + 7 units, all at the product's 50 selling price: 10 * 50 = 500.
        var row = TableRow(html, "product", mixed.Id);
        Assert.Equal("3", Cell(row, "variants"));
        Assert.Equal("10", Cell(row, "units"));
        Assert.Equal(Money(500m), Cell(row, "stock-value"));
        Assert.Contains("data-flag=\"low\"", row);
        Assert.Contains("data-flag=\"out\"", row);
        Assert.Contains(mixed.NameAr, WebUtility.HtmlDecode(row));
        Assert.DoesNotContain("data-flag", TableRow(html, "product", healthy.Id));

        // Low stock (1 to 5) and out of stock are listed by variant; the 7-unit one, the switched-off one and the
        // archived product are in neither.
        var low = Regex.Match(html, "data-list=\"low-stock\">.*?data-list=\"out-of-stock\"", RegexOptions.Singleline).Value;
        var outList = Regex.Match(html, "data-list=\"out-of-stock\">.*", RegexOptions.Singleline).Value;
        Assert.Contains($"data-sku=\"{mixed.Skus[0]}\"", low);
        Assert.DoesNotContain($"data-sku=\"{mixed.Skus[1]}\"", low);
        Assert.Contains($"data-sku=\"{mixed.Skus[1]}\"", outList);
        Assert.DoesNotContain($"data-sku=\"{mixed.Skus[0]}\"", outList);
        foreach (var sku in new[] { mixed.Skus[2], mixed.Skus[3], archived.Skus[0] })
        {
            Assert.DoesNotContain($"data-sku=\"{sku}\"", html);
        }

        Assert.DoesNotContain($"data-product=\"{archived.Id}\"", html);

        // The page says what the value is measured at, since the data holds no cost.
        Assert.Contains("data-note=\"no-cost-price\"", html);
        Assert.Contains("selling price", html);
    }

    [Fact]
    public async Task The_stock_report_can_be_narrowed_by_category_and_brand_and_totals_follow()
    {
        var admin = await NewAdminAsync();
        var browser = await NewAdminBrowserAsync();
        var skin = await NewProductAsync(admin, "Narrow Cream", 80m, stock: 4, category: "haircare", brand: "Maison Orient");
        await NewProductAsync(admin, "Narrow Other", 80m, stock: 40);

        var html = await browser.GetHtmlAsync("/admin/reports/stock?category=haircare&brand=maison-orient");

        // The report filters on slugs; the product columns hold keys, so the truth query joins out to them.
        const string stockFilter =
            "FROM ProductVariants v JOIN Products p ON p.Id = v.ProductId "
            + "JOIN Categories c ON c.Id = p.CategoryId JOIN Brands b ON b.Id = p.BrandId "
            + "WHERE v.IsActive = 1 AND p.Status <> 'Archived' AND c.Slug = 'haircare' AND b.Slug = 'maison-orient'";
        var units = await ScalarAsync<int>($"SELECT COALESCE(SUM(v.Stock), 0) {stockFilter}");
        var value = await ScalarAsync<decimal>($"SELECT COALESCE(SUM(v.Stock * v.Price), 0) {stockFilter}");
        Assert.Equal(units.ToString(), Metric(html, "units"));
        Assert.Equal(Money(value), Metric(html, "stock-value"));
        Assert.Contains($"data-product=\"{skin.Id}\"", html);
        Assert.Matches("<option value=\"haircare\" selected", html);

        var empty = await browser.GetHtmlAsync("/admin/reports/stock?category=tools&brand=maison-orient");
        Assert.Equal("0", Metric(empty, "units"));
        Assert.Contains("data-empty=\"stock\"", empty);
    }

    // ---------------------------------------------------------------- CSV

    private static string Utf8WithoutBom(byte[] bytes)
    {
        Assert.True(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "the file must start with a UTF-8 byte-order mark");
        return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
    }

    /// <summary>A strict RFC 4180 reader: quoted fields may hold commas, doubled quotes and line breaks.</summary>
    private static List<List<string>> ParseCsv(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;

        for (var index = 0; index < text.Length; index++)
        {
            var c = text[index];
            if (quoted)
            {
                if (c == '"' && index + 1 < text.Length && text[index + 1] == '"')
                {
                    field.Append('"');
                    index++;
                }
                else if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    field.Append(c);
                }
            }
            else if (c == '"' && field.Length == 0)
            {
                quoted = true;
            }
            else if (c == ',')
            {
                row.Add(field.ToString());
                field.Clear();
            }
            else if (c == '\r' && index + 1 < text.Length && text[index + 1] == '\n')
            {
                row.Add(field.ToString());
                field.Clear();
                rows.Add(row);
                row = new List<string>();
                index++;
            }
            else
            {
                field.Append(c);
            }
        }

        Assert.False(quoted, "a quoted field was never closed");
        Assert.Empty(field.ToString());
        Assert.Empty(row);
        return rows;
    }

    [Fact]
    public async Task The_products_export_is_a_utf8_csv_with_a_bom_that_quotes_and_neutralises_cells_and_formats_numbers_plainly()
    {
        RequireCairoTimeZone();
        var admin = await NewAdminAsync();
        var browser = await NewAdminBrowserAsync();
        var suffix = Guid.NewGuid().ToString("N")[..8];

        var names = new Dictionary<string, string>
        {
            ["comma"] = $"Comma, \"Quote\" {suffix}",
            ["newline"] = $"Line one\nLine two {suffix}",
            ["equals"] = $"=HYPERLINK(\"http://evil.example\",\"x\") {suffix}",
            ["plus"] = $"+1 {suffix}",
            ["minus"] = $"-2 {suffix}",
            ["at"] = $"@SUM(A1) {suffix}",
            ["tab"] = $"\tTabbed {suffix}",
            ["plain"] = $"Plain {suffix}"
        };

        var products = new Dictionary<string, NewProduct>();
        foreach (var (key, name) in names)
        {
            products[key] = await NewProductAsync(
                admin, name, "عطر " + key + " " + suffix, 1234.5m, "makeup", "Luma Signature", "published", (100, true));
        }

        await OrderAtAsync(
            "2015-03-10T10:00:00",
            products.Values.Select(product => (product.VariantIds[0], 2)).ToArray());

        var response = await browser.GetAsync("/admin/reports/export/products?from=2015-03-01&to=2015-03-31&sort=value");
        var bytes = await response.Content.ReadAsByteArrayAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv; charset=utf-8", response.Content.Headers.ContentType!.ToString());
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("luma-products-2015-03-01_to_2015-03-31.csv", response.Content.Headers.ContentDisposition.FileName!.Trim('"'));

        var text = Utf8WithoutBom(bytes);
        Assert.Equal(
            "Product ID,Product (English),Product (Arabic),Brand,Category,Units sold,Order value,Share of total (%)",
            text[..text.IndexOf("\r\n", StringComparison.Ordinal)]);

        // RFC 4180 quoting, as written.
        Assert.Contains($"\"Comma, \"\"Quote\"\" {suffix}\"", text);
        Assert.Contains($"\"Line one\nLine two {suffix}\"", text);

        var rows = ParseCsv(text);
        var byId = rows.Skip(1).ToDictionary(row => row[0]);
        Assert.Equal(names.Count, rows.Count - 1);

        string English(string key) => byId[products[key].Id][1];

        // Round trip of the awkward names, and the formula guard on every cell that could start one.
        Assert.Equal(names["comma"], English("comma"));
        Assert.Equal(names["newline"], English("newline"));
        Assert.Equal(names["plain"], English("plain"));
        Assert.Equal("'" + names["equals"], English("equals"));
        Assert.Equal("'" + names["plus"], English("plus"));
        Assert.Equal("'" + names["minus"], English("minus"));
        Assert.Equal("'" + names["at"], English("at"));
        Assert.Equal("'" + names["tab"], English("tab"));

        // Arabic survives (the BOM is what makes Excel read it as UTF-8), brand and category are names.
        Assert.Equal("عطر plain " + suffix, byId[products["plain"].Id][2]);
        Assert.Equal("Luma Signature", byId[products["plain"].Id][3]);
        Assert.Equal("Makeup", byId[products["plain"].Id][4]);

        // Dot decimals, no thousands separator, no currency: 2 x 1234.50.
        Assert.Equal("2", byId[products["plain"].Id][5]);
        Assert.Equal("2469.00", byId[products["plain"].Id][6]);
        Assert.Equal("12.50", byId[products["plain"].Id][7]);
        Assert.DoesNotContain("2,469", text);
        Assert.DoesNotContain("EGP", text);
    }

    [Fact]
    public async Task The_sales_export_has_a_row_per_period_with_the_databases_figures_in_invariant_format()
    {
        RequireCairoTimeZone();
        var admin = await NewAdminAsync();
        var browser = await NewAdminBrowserAsync();
        var variant = await NewVariantAsync(price: 1234.5m);
        var first = await OrderAtAsync("2012-05-06T10:00:00", new[] { (variant, 2) });
        var cancelled = await OrderAtAsync("2012-05-07T10:00:00", new[] { (variant, 1) });
        await CancelAsync(admin, cancelled);

        var response = await browser.GetAsync("/admin/reports/export/sales?from=2012-05-05&to=2012-05-08&group=day");
        var rows = ParseCsv(Utf8WithoutBom(await response.Content.ReadAsByteArrayAsync()));

        Assert.Equal("luma-sales-2012-05-05_to_2012-05-08.csv", response.Content.Headers.ContentDisposition!.FileName!.Trim('"'));
        var header = rows[0];
        Assert.Equal(
            new[]
            {
                "Period", "Period start", "Period end", "Orders", "Units sold", "Gross sales", "Discounts", "Delivery fees",
                "Order value", "Average order value", "Cancelled orders", "Cancelled value", "Cash collected"
            },
            header);
        Assert.Equal(5, rows.Count); // header + 4 days

        string Value(List<string> row, string column) => row[header.IndexOf(column)];

        var truth = await TruthAsync("2012-05-05T22:00:00", "2012-05-06T22:00:00");
        var day = rows.Single(row => Value(row, "Period start") == "2012-05-06");
        Assert.Equal("06 May 2012", Value(day, "Period"));
        Assert.Equal("1", Value(day, "Orders"));
        Assert.Equal("2", Value(day, "Units sold"));
        Assert.Equal("2469.00", Value(day, "Gross sales"));
        Assert.Equal(truth.Delivery.ToString("0.00", CultureInfo.InvariantCulture), Value(day, "Delivery fees"));
        Assert.Equal(truth.Value.ToString("0.00", CultureInfo.InvariantCulture), Value(day, "Order value"));
        Assert.Equal(first.Total.ToString("0.00", CultureInfo.InvariantCulture), Value(day, "Average order value"));

        var cancelledDay = rows.Single(row => Value(row, "Period start") == "2012-05-07");
        Assert.Equal("0", Value(cancelledDay, "Orders"));
        Assert.Equal("1", Value(cancelledDay, "Cancelled orders"));
        Assert.Equal(cancelled.Total.ToString("0.00", CultureInfo.InvariantCulture), Value(cancelledDay, "Cancelled value"));
    }

    [Fact]
    public async Task The_coupon_and_stock_exports_list_what_their_pages_show()
    {
        var admin = await NewAdminAsync();
        var browser = await NewAdminBrowserAsync();
        var variant = await NewVariantAsync(price: 400m, stock: 100);
        var code = await CreateCouponAsync(admin, NewCode(), usageLimit: 5, percent: 10m);
        await OrderAtAsync("2013-04-10T10:00:00", new[] { (variant, 1) }, code);

        var coupons = ParseCsv(Utf8WithoutBom(
            await (await browser.GetAsync("/admin/reports/export/coupons?from=2013-04-01&to=2013-04-30")).Content.ReadAsByteArrayAsync()));
        Assert.Equal("Code", coupons[0][0]);
        var row = Assert.Single(coupons.Skip(1));
        Assert.Equal(code, row[0]);
        Assert.Equal("percentage", row[1]);
        Assert.Equal("10.00", row[2]);
        Assert.Equal("1", row[3]);
        Assert.Equal("40.00", row[5]);
        Assert.Equal("Live", row[8]);

        var stockResponse = await browser.GetAsync("/admin/reports/export/stock");
        var stock = ParseCsv(Utf8WithoutBom(await stockResponse.Content.ReadAsByteArrayAsync()));
        var variants = await ScalarAsync<int>(
            "SELECT COUNT(*) FROM ProductVariants v JOIN Products p ON p.Id = v.ProductId WHERE v.IsActive = 1 AND p.Status <> 'Archived'");
        Assert.Equal(variants + 1, stock.Count);
        Assert.StartsWith("luma-stock-", stockResponse.Content.Headers.ContentDisposition!.FileName!.Trim('"'));
        var sku = await ScalarAsync<string>("SELECT Sku FROM ProductVariants WHERE Id = @id", ("@id", variant));
        var ours = stock.Single(r => r[5] == sku);
        Assert.Equal("400.00", ours[9]);
        Assert.Equal("99", ours[10]);
        Assert.Equal("39600.00", ours[11]);
        Assert.Equal("OK", ours[12]);
    }

    [Fact]
    public async Task Exports_refuse_what_the_page_refuses_and_unknown_reports_do_not_exist()
    {
        var browser = await NewAdminBrowserAsync();

        var tooLong = await browser.GetAsync("/admin/reports/export/sales?from=2020-01-01&to=2021-06-01&group=day");
        Assert.Equal(HttpStatusCode.Redirect, tooLong.StatusCode);
        Assert.Equal("/admin/reports?from=2020-01-01&to=2021-06-01&group=day", AdminBrowser.RedirectTarget(tooLong));

        var badCategory = await browser.GetAsync("/admin/reports/export/products?from=2020-01-01&to=2020-01-31&category=nope");
        Assert.Equal(HttpStatusCode.Redirect, badCategory.StatusCode);
        Assert.StartsWith("/admin/reports/products?", AdminBrowser.RedirectTarget(badCategory));

        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("/admin/reports/export/orders?from=2020-01-01&to=2020-01-31")).StatusCode);
    }

    [Fact]
    public async Task Every_page_links_its_own_export_with_the_query_it_was_opened_with()
    {
        var browser = await NewAdminBrowserAsync();

        string ExportLink(string html, string report)
        {
            var match = Regex.Match(html, $"href=\"(/admin/reports/export/{report}[^\"]*)\"");
            Assert.True(match.Success, "no export link on the page: " + Regex.Match(html, "<a[^>]*data-export[^>]*>").Value);
            return WebUtility.HtmlDecode(match.Groups[1].Value);
        }

        Assert.Equal(
            "/admin/reports/export/sales?from=2020-03-01&to=2020-03-31&group=week",
            ExportLink(await browser.GetHtmlAsync(Sales("2020-03-01", "2020-03-31", "week")), "sales"));
        Assert.Equal(
            "/admin/reports/export/products?from=2020-03-01&to=2020-03-31&category=skincare&sort=units",
            ExportLink(await browser.GetHtmlAsync("/admin/reports/products?from=2020-03-01&to=2020-03-31&category=skincare&sort=units"), "products"));
        Assert.Equal(
            "/admin/reports/export/coupons?from=2020-03-01&to=2020-03-31",
            ExportLink(await browser.GetHtmlAsync("/admin/reports/coupons?from=2020-03-01&to=2020-03-31"), "coupons"));
        Assert.Equal(
            "/admin/reports/export/stock?category=skincare",
            ExportLink(await browser.GetHtmlAsync("/admin/reports/stock?category=skincare"), "stock"));

        // A page that refused its range has nothing to export.
        Assert.DoesNotContain("data-export=", await browser.GetHtmlAsync("/admin/reports?from=2020-03-10&to=2020-03-01"));
    }

    // ---------------------------------------------------------------- the pages themselves

    [Fact]
    public async Task Reports_are_for_administrators_only_and_never_cached()
    {
        var anonymous = NewBrowser();
        var (customer, _) = await NewLoggedInSessionAsync();

        foreach (var path in new[]
                 {
                     "/admin/reports", "/admin/reports/products", "/admin/reports/coupons", "/admin/reports/stock",
                     "/admin/reports/export/sales?from=2020-03-01&to=2020-03-31", "/admin/reports/export/stock"
                 })
        {
            var visitor = await anonymous.GetAsync(path);
            Assert.Equal(HttpStatusCode.Redirect, visitor.StatusCode);
            Assert.StartsWith("/admin/account/login", AdminBrowser.RedirectTarget(visitor));

            var shopper = await customer.Client.GetAsync(path);
            Assert.Equal(HttpStatusCode.Redirect, shopper.StatusCode);
            Assert.StartsWith("/admin/account/denied", AdminBrowser.RedirectTarget(shopper));
        }

        var admin = await NewAdminBrowserAsync();
        var page = await admin.GetAsync("/admin/reports?from=2020-03-01&to=2020-03-31");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("no-store", page.Headers.CacheControl!.ToString());
        var export = await admin.GetAsync("/admin/reports/export/stock");
        Assert.Contains("no-store", export.Headers.CacheControl!.ToString());
    }

    [Fact]
    public async Task The_report_pages_need_no_javascript_of_their_own_and_are_free_of_inline_script()
    {
        var browser = await NewAdminBrowserAsync();

        foreach (var path in new[]
                 {
                     "/admin/reports?from=2020-03-01&to=2020-03-31",
                     "/admin/reports/products?from=2020-03-01&to=2020-03-31",
                     "/admin/reports/coupons?from=2020-03-01&to=2020-03-31",
                     "/admin/reports/stock",
                     "/admin/reports?from=2020-03-10&to=2020-03-01"
                 })
        {
            var html = await browser.GetHtmlAsync(path);

            HtmlAssert.CspClean(html, path);

            // Only the layout's own scripts load (Bootstrap, the shared admin script, the uploader); the report adds
            // none and asks for no script behaviour through data attributes.
            var scripts = Regex.Matches(html, "<script[^>]*\\ssrc=\"([^\"]+)\"").Select(match => match.Groups[1].Value).ToArray();
            Assert.Equal(3, scripts.Length);
            Assert.All(scripts, source => Assert.DoesNotContain("pages/", source));
            Assert.DoesNotContain("data-auto-submit", html);
            Assert.DoesNotContain("data-confirm=", html);
            Assert.DoesNotContain("<style", html, StringComparison.OrdinalIgnoreCase);

            // The range form is a plain GET form with a submit button, so it works without a script.
            Assert.Matches("<form[^>]*method=\"get\"", html);
            Assert.Contains("<button type=\"submit\" class=\"btn btn-primary\">Show report</button>", html);

            Assert.Contains("type=\"submit\"", html);
        }
    }
}
