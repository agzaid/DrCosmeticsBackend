using System.Net;
using System.Text.RegularExpressions;
using LumaBeauty.Api.Areas.Admin.Infrastructure;
using LumaBeauty.IntegrationTests.Infrastructure;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// The inventory pages: the stock list, the guarded adjustment and the ledger. Stock and ledger rows are asserted
/// against the database, and the ledger pages against what really happened (adjustments, checkouts, cancellations).
/// </summary>
public sealed class AdminStockTests : AdminAreaTestBase
{
    public AdminStockTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private sealed record Admin(AdminBrowser Browser, string UserId, string Email);

    private sealed record StockProduct(string ProductId, string Name, IReadOnlyDictionary<string, (string Id, string Sku)> Variants);

    private async Task<Admin> NewStockAdminAsync()
    {
        var email = $"stock-admin-{Guid.NewGuid():N}@example.com";
        var (userId, _, password) = await CreateUserAsync(email, admin: true);
        var browser = NewBrowser();
        await browser.SignInAsync(email, password);
        return new Admin(browser, userId, email);
    }

    private static string Token() => Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();

    /// <summary>One product whose variants all carry the SKU prefix STK-{token}, so a search for the token finds exactly them.</summary>
    private async Task<StockProduct> NewProductAsync(string token, params (string Key, int Stock, bool Active)[] variants)
    {
        var admin = await base.NewAdminAsync();
        var name = $"Glow {token}";
        var payload = variants.Select(variant => (object)new
        {
            id = (string?)null,
            sku = $"STK-{token}-{variant.Key}",
            shadeName = new { en = $"Shade {variant.Key}", ar = $"درجة {variant.Key}" },
            shadeHex = "#aa5544",
            size = "8g",
            price = 100m,
            stock = variant.Stock,
            isActive = variant.Active
        }).ToArray();

        var product = await CreateProductAsync(admin, name, 100m, payload);
        var ids = product["variants"]!.AsArray().ToDictionary(
            item => item!["sku"]!.GetValue<string>(), item => item!["id"]!.GetValue<string>());

        return new StockProduct(
            product["id"]!.GetValue<string>(),
            name,
            variants.ToDictionary(
                variant => variant.Key,
                variant =>
                {
                    var sku = $"STK-{token}-{variant.Key}";
                    return (ids[sku], sku);
                }));
    }

    private async Task<(string Id, string Sku)> NewSingleAsync(int stock = 20)
    {
        var fixture = await NewProductAsync(Token(), ("A", stock, true));
        return fixture.Variants["A"];
    }

    private static List<KeyValuePair<string, string>> AdjustForm(
        string mode, string? delta = null, string? newStock = null, string? version = null,
        string? preset = "Stock received", string? note = null, string? search = null, string? state = null) =>
        new()
        {
            new("Mode", mode),
            new("Delta", delta ?? string.Empty),
            new("NewStock", newStock ?? string.Empty),
            new("ExpectedVersion", version ?? string.Empty),
            new("ReasonPreset", preset ?? string.Empty),
            new("ReasonNote", note ?? string.Empty),
            new("List.Search", search ?? string.Empty),
            new("List.State", state ?? string.Empty),
            new("List.ActiveOnly", "false"),
            new("List.Sort", string.Empty),
            new("List.Page", "1")
        };

    private static string Decode(string html) => WebUtility.HtmlDecode(html);

    private static async Task<string> VersionShownAsync(AdminBrowser browser, string variantId) =>
        AdminBrowser.FieldValue(await browser.GetHtmlAsync($"/admin/stock/adjust/{variantId}"), "ExpectedVersion")!;

    [Fact]
    public async Task Adding_units_changes_the_real_stock_writes_the_ledger_and_returns_to_the_filtered_list()
    {
        var admin = await NewStockAdminAsync();
        var (variantId, sku) = await NewSingleAsync(stock: 20);
        var mark = await LedgerHighWaterAsync(variantId);

        var response = await admin.Browser.PostFormAsync(
            $"/admin/stock/adjust/{variantId}",
            AdjustForm("delta", delta: "5", note: "pallet 7", search: sku, state: "low"));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal($"/admin/stock?search={sku}&state=low", AdminBrowser.RedirectTarget(response));
        Assert.Equal(25, await StockOfAsync(variantId));

        var entry = Assert.Single(await LedgerSinceAsync(variantId, mark));
        Assert.Equal((5, 20, 25), (entry.Delta, entry.PreviousStock, entry.NewStock));
        Assert.Equal("Stock received: pallet 7", entry.Reason);
        Assert.Equal(admin.UserId, await ScalarAsync<string>("SELECT ActorId FROM InventoryAdjustments WHERE Id = @id", ("@id", entry.Id)));

        var list = Decode(await admin.Browser.GetHtmlAsync("/admin/stock?search=" + sku));
        Assert.Contains($"{sku}: 20 -> 25", list);
        Assert.Matches($"data-variant=\"{variantId}\" data-sku=\"{sku}\" data-stock=\"25\"", list);

        var history = await admin.Browser.GetHtmlAsync($"/admin/stock/history/{variantId}");
        Assert.Contains("Stock received: pallet 7", Decode(history));
        Assert.Contains(admin.Email, history);
        Assert.Contains("20 &rarr; 25", history);
        Assert.Matches("data-delta=\"5\"", history);
    }

    [Fact]
    public async Task Removing_units_works_and_going_below_zero_is_refused_with_nothing_written()
    {
        var admin = await NewStockAdminAsync();
        var (variantId, _) = await NewSingleAsync(stock: 3);
        var mark = await LedgerHighWaterAsync(variantId);

        var tooMany = await admin.Browser.PostFormAsync($"/admin/stock/adjust/{variantId}", AdjustForm("delta", delta: "-4", preset: "Damaged or expired"));
        var html = await tooMany.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, tooMany.StatusCode);
        Assert.Matches(@"data-valmsg-for=""Delta""[^>]*>\s*Cannot remove 4: only 3 in stock", html);
        Assert.Equal(3, await StockOfAsync(variantId));
        Assert.Empty(await LedgerSinceAsync(variantId, mark));
        Assert.Equal("-4", AdminBrowser.FieldValue(html, "Delta"));

        var fine = await admin.Browser.PostFormAsync($"/admin/stock/adjust/{variantId}", AdjustForm("delta", delta: "-3", preset: "Damaged or expired"));
        Assert.Equal(HttpStatusCode.Redirect, fine.StatusCode);
        Assert.Equal(0, await StockOfAsync(variantId));
        Assert.Equal(-3, Assert.Single(await LedgerSinceAsync(variantId, mark)).Delta);
    }

    [Fact]
    public async Task Setting_the_exact_count_with_the_shown_version_applies_it_and_records_the_difference()
    {
        var admin = await NewStockAdminAsync();
        var (variantId, _) = await NewSingleAsync(stock: 20);
        var mark = await LedgerHighWaterAsync(variantId);

        var page = await admin.Browser.GetHtmlAsync($"/admin/stock/adjust/{variantId}");
        var version = AdminBrowser.FieldValue(page, "ExpectedVersion");
        Assert.Equal(await RowVersionOfAsync(variantId), version);

        var response = await admin.Browser.PostFormAsync(
            $"/admin/stock/adjust/{variantId}",
            AdjustForm("set", newStock: "33", version: version, preset: "Stock-take correction"),
            tokenPage: $"/admin/stock/adjust/{variantId}");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(33, await StockOfAsync(variantId));
        var entry = Assert.Single(await LedgerSinceAsync(variantId, mark));
        Assert.Equal((13, 20, 33, "Stock-take correction"), (entry.Delta, entry.PreviousStock, entry.NewStock, entry.Reason));
    }

    [Fact]
    public async Task An_exact_count_based_on_a_stale_version_is_refused_and_the_current_stock_is_shown()
    {
        var admin = await NewStockAdminAsync();
        var (variantId, _) = await NewSingleAsync(stock: 20);
        var version = await VersionShownAsync(admin.Browser, variantId);

        // A customer buys 2 while the administrator is counting.
        await PlaceOrderAsync(new[] { (variantId, 2) });
        Assert.Equal(18, await StockOfAsync(variantId));
        var mark = await LedgerHighWaterAsync(variantId);

        var response = await admin.Browser.PostFormAsync(
            $"/admin/stock/adjust/{variantId}",
            AdjustForm("set", newStock: "50", version: version, preset: "Stock-take correction"),
            tokenPage: $"/admin/stock/adjust/{variantId}");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("The stock changed while you were working: it is now 18. Nothing was saved.", html);
        Assert.Contains("Reload this page", html);
        Assert.Contains("data-conflict", html);
        Assert.Matches(@"data-current-stock=""18""", html);
        Assert.Equal(18, await StockOfAsync(variantId));
        Assert.Empty(await LedgerSinceAsync(variantId, mark));

        // Reloading hands out the current version, and the count then goes through.
        var fresh = await VersionShownAsync(admin.Browser, variantId);
        Assert.NotEqual(version, fresh);
        var retry = await admin.Browser.PostFormAsync(
            $"/admin/stock/adjust/{variantId}",
            AdjustForm("set", newStock: "50", version: fresh, preset: "Stock-take correction"),
            tokenPage: $"/admin/stock/adjust/{variantId}");
        Assert.Equal(HttpStatusCode.Redirect, retry.StatusCode);
        Assert.Equal(50, await StockOfAsync(variantId));
    }

    [Fact]
    public async Task Missing_or_incomplete_input_is_shown_beside_the_fields_and_nothing_is_written()
    {
        var admin = await NewStockAdminAsync();
        var (variantId, _) = await NewSingleAsync(stock: 10);
        var mark = await LedgerHighWaterAsync(variantId);

        async Task<string> PostAsync(List<KeyValuePair<string, string>> form)
        {
            var response = await admin.Browser.PostFormAsync($"/admin/stock/adjust/{variantId}", form);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await response.Content.ReadAsStringAsync();
        }

        var noReason = await PostAsync(AdjustForm("delta", delta: "2", preset: ""));
        Assert.Matches(@"data-valmsg-for=""ReasonPreset""[^>]*>\s*Choose a reason\.", noReason);

        var otherWithoutNote = await PostAsync(AdjustForm("delta", delta: "2", preset: "Other"));
        Assert.Matches(@"data-valmsg-for=""ReasonNote""[^>]*>\s*Describe the reason\.", otherWithoutNote);

        var zero = await PostAsync(AdjustForm("delta", delta: "0"));
        Assert.Matches(@"data-valmsg-for=""Delta""[^>]*>\s*A change of 0 does nothing", zero);

        var empty = await PostAsync(AdjustForm("delta"));
        Assert.Matches(@"data-valmsg-for=""Delta""[^>]*>\s*Enter how many units", empty);

        var negativeCount = await PostAsync(AdjustForm("set", newStock: "-1", version: await RowVersionOfAsync(variantId)));
        Assert.Matches(@"data-valmsg-for=""NewStock""[^>]*>\s*Enter a whole number between 0", negativeCount);

        var noCount = await PostAsync(AdjustForm("set", version: await RowVersionOfAsync(variantId)));
        Assert.Matches(@"data-valmsg-for=""NewStock""[^>]*>\s*Enter the counted stock", noCount);

        Assert.Equal(10, await StockOfAsync(variantId));
        Assert.Empty(await LedgerSinceAsync(variantId, mark));

        // "Other" with a note is a complete reason, recorded as the note.
        var ok = await admin.Browser.PostFormAsync($"/admin/stock/adjust/{variantId}", AdjustForm("delta", delta: "2", preset: "Other", note: "Gift to a partner"));
        Assert.Equal(HttpStatusCode.Redirect, ok.StatusCode);
        Assert.Equal("Gift to a partner", Assert.Single(await LedgerSinceAsync(variantId, mark)).Reason);
    }

    [Fact]
    public async Task The_list_filters_by_stock_level_and_activity()
    {
        var admin = await NewStockAdminAsync();
        var token = Token();
        var fixture = await NewProductAsync(token, ("OUT", 0, true), ("LOW", 3, true), ("EDGE", 5, true), ("FULL", 6, true), ("OFF", 2, false));
        string Sku(string key) => fixture.Variants[key].Sku;

        async Task<string> ListAsync(string extra) => await admin.Browser.GetHtmlAsync($"/admin/stock?search={token}{extra}");

        var all = await ListAsync(string.Empty);
        foreach (var key in fixture.Variants.Keys)
        {
            Assert.Contains($"data-sku=\"{Sku(key)}\"", all);
        }

        var low = await ListAsync("&state=low");
        Assert.All(new[] { "LOW", "EDGE", "OFF" }, key => Assert.Contains($"data-sku=\"{Sku(key)}\"", low));
        Assert.All(new[] { "OUT", "FULL" }, key => Assert.DoesNotContain($"data-sku=\"{Sku(key)}\"", low));

        var out_ = await ListAsync("&state=out");
        Assert.Contains($"data-sku=\"{Sku("OUT")}\"", out_);
        Assert.DoesNotContain($"data-sku=\"{Sku("LOW")}\"", out_);

        var inStock = await ListAsync("&state=in");
        Assert.Contains($"data-sku=\"{Sku("FULL")}\"", inStock);
        Assert.DoesNotContain($"data-sku=\"{Sku("EDGE")}\"", inStock);

        var activeLow = await ListAsync("&state=low&activeOnly=true");
        Assert.Contains($"data-sku=\"{Sku("LOW")}\"", activeLow);
        Assert.DoesNotContain($"data-sku=\"{Sku("OFF")}\"", activeLow);

        Assert.Contains("data-empty=\"stock\"", await admin.Browser.GetHtmlAsync($"/admin/stock?search={token}ZZZ&state=out&activeOnly=true"));
    }

    [Fact]
    public async Task The_list_is_sorted_by_lowest_stock_first_and_can_be_re_sorted()
    {
        var admin = await NewStockAdminAsync();
        var token = Token();
        var fixture = await NewProductAsync(token, ("B", 9, true), ("A", 4, true), ("C", 0, true));
        string Sku(string key) => fixture.Variants[key].Sku;

        static int[] Positions(string html, params string[] skus) => skus.Select(sku => html.IndexOf($"data-sku=\"{sku}\"", StringComparison.Ordinal)).ToArray();

        var byStock = await admin.Browser.GetHtmlAsync($"/admin/stock?search={token}");
        var asc = Positions(byStock, Sku("C"), Sku("A"), Sku("B"));
        Assert.True(asc[0] > 0 && asc[0] < asc[1] && asc[1] < asc[2], "expected 0, 4, 9");

        var desc = Positions(await admin.Browser.GetHtmlAsync($"/admin/stock?search={token}&sort=stock-desc"), Sku("B"), Sku("A"), Sku("C"));
        Assert.True(desc[0] > 0 && desc[0] < desc[1] && desc[1] < desc[2], "expected 9, 4, 0");

        var bySku = Positions(await admin.Browser.GetHtmlAsync($"/admin/stock?search={token}&sort=sku"), Sku("A"), Sku("B"), Sku("C"));
        Assert.True(bySku[0] > 0 && bySku[0] < bySku[1] && bySku[1] < bySku[2], "expected A, B, C");
    }

    [Fact]
    public async Task Search_finds_variants_by_sku_by_both_product_names_and_by_shade()
    {
        var admin = await NewStockAdminAsync();
        var token = Token();
        var other = Token();
        var fixture = await NewProductAsync(token, ("ONE", 7, true), ("TWO", 8, true));
        var unrelated = await NewProductAsync(other, ("ONE", 7, true));

        var bySku = await admin.Browser.GetHtmlAsync($"/admin/stock?search={fixture.Variants["ONE"].Sku.ToLowerInvariant()}");
        Assert.Contains($"data-sku=\"{fixture.Variants["ONE"].Sku}\"", bySku);
        Assert.DoesNotContain($"data-sku=\"{fixture.Variants["TWO"].Sku}\"", bySku);

        var byEnglishName = await admin.Browser.GetHtmlAsync($"/admin/stock?search={Uri.EscapeDataString(fixture.Name.ToLowerInvariant())}");
        Assert.Contains($"data-sku=\"{fixture.Variants["TWO"].Sku}\"", byEnglishName);
        Assert.DoesNotContain($"data-sku=\"{unrelated.Variants["ONE"].Sku}\"", byEnglishName);

        // The helper names the Arabic product "منتج <English name>"; both names are searched.
        var arabic = await admin.Browser.GetHtmlAsync($"/admin/stock?search={Uri.EscapeDataString("منتج " + fixture.Name)}");
        Assert.Contains($"data-sku=\"{fixture.Variants["ONE"].Sku}\"", arabic);
        Assert.DoesNotContain($"data-sku=\"{unrelated.Variants["ONE"].Sku}\"", arabic);

        var byShade = await admin.Browser.GetHtmlAsync($"/admin/stock?search={Uri.EscapeDataString($"Shade TWO")}&state=in");
        Assert.Contains($"data-sku=\"{fixture.Variants["TWO"].Sku}\"", byShade);
        Assert.Contains("درجة TWO", Decode(byShade));
    }

    [Fact]
    public async Task The_list_is_paged_24_to_a_page_and_keeps_its_filters_in_the_page_links()
    {
        var admin = await NewStockAdminAsync();
        var token = Token();
        var fixture = await NewProductAsync(token, Enumerable.Range(0, 26).Select(index => ($"V{index:00}", index, true)).ToArray());

        var first = await admin.Browser.GetHtmlAsync($"/admin/stock?search={token}&sort=sku");
        var second = await admin.Browser.GetHtmlAsync($"/admin/stock?search={token}&sort=sku&page=2");

        Assert.Equal(24, Regex.Matches(first, "data-variant=\"").Count);
        Assert.Equal(2, Regex.Matches(second, "data-variant=\"").Count);
        Assert.Contains("Showing 1-24 of 26", first);
        Assert.Contains("Showing 25-26 of 26", second);
        Assert.Contains($"search={token}&amp;sort=sku&amp;page=2", first);
        Assert.Contains($"data-sku=\"{fixture.Variants["V25"].Sku}\"", second);

        // The adjust link carries the filter and the page so the administrator comes back to the same place.
        var link = Regex.Match(second, $"href=\"(/admin/stock/adjust/{fixture.Variants["V25"].Id}[^\"]*)\"");
        Assert.True(link.Success, "no adjust link in: " + Regex.Match(second, "<a [^>]*adjust[^>]*>").Value);
        Assert.Equal($"/admin/stock/adjust/{fixture.Variants["V25"].Id}?search={token}&sort=sku&page=2", Decode(link.Groups[1].Value));
    }

    [Fact]
    public async Task The_ledger_shows_who_changed_the_stock_when_and_why_and_reconciles_with_the_stock()
    {
        var admin = await NewStockAdminAsync();
        var (variantId, sku) = await NewSingleAsync(stock: 20);

        // A mix of everything that writes the ledger: two administrator adjustments, a checkout and a cancellation.
        await admin.Browser.PostFormAsync($"/admin/stock/adjust/{variantId}", AdjustForm("delta", delta: "5", preset: "Customer return"));
        await admin.Browser.PostFormAsync(
            $"/admin/stock/adjust/{variantId}",
            AdjustForm("set", newStock: "40", version: await VersionShownAsync(admin.Browser, variantId), preset: "Stock-take correction"),
            tokenPage: $"/admin/stock/adjust/{variantId}");
        var order = await PlaceOrderAsync(new[] { (variantId, 3) });
        Assert.Equal(37, await StockOfAsync(variantId));

        var rows = await LedgerSinceAsync(variantId, 0);
        Assert.Equal(3, rows.Count);
        var firstPrevious = rows[0].PreviousStock;
        Assert.Equal(20, firstPrevious);
        Assert.Equal(await StockOfAsync(variantId) - firstPrevious, rows.Sum(row => row.Delta));

        var history = await admin.Browser.GetHtmlAsync($"/admin/stock/history/{variantId}");
        Assert.Contains("Customer return", history);
        Assert.Contains("Stock-take correction", history);
        Assert.Contains(order.OrderNumber, history);
        Assert.Contains("Order placed", history);
        Assert.Contains("data-delta=\"-3\"", history);
        Assert.Contains("25 &rarr; 40", history);
        Assert.Contains("40 &rarr; 37", history);
        Assert.Contains(admin.Email, history);
        Assert.Contains("data-reconciled=\"true\"", history);

        // The same entries are in the whole ledger, found by SKU or by order number.
        var bySku = await admin.Browser.GetHtmlAsync($"/admin/stock/ledger?search={sku}");
        Assert.Equal(3, Regex.Matches(bySku, "data-entry=\"").Count);
        var byOrder = await admin.Browser.GetHtmlAsync($"/admin/stock/ledger?search={order.OrderNumber}");
        Assert.Equal(1, Regex.Matches(byOrder, "data-entry=\"").Count);

        // Stock changed behind the ledger's back is reported instead of papered over.
        await SetStockAsync(variantId, 99);
        Assert.Contains("data-reconciled=\"false\"", await admin.Browser.GetHtmlAsync($"/admin/stock/history/{variantId}"));
    }

    [Fact]
    public async Task A_checkout_appears_in_the_ledger_with_its_order_number_and_the_customer_and_a_cancellation_restores_it()
    {
        var admin = await NewStockAdminAsync();
        var (variantId, sku) = await NewSingleAsync(stock: 10);
        var order = await PlaceOrderAsync(new[] { (variantId, 4) });
        var buyerEmail = await ScalarAsync<string>(
            "SELECT u.Email FROM Orders o JOIN AspNetUsers u ON u.Id = o.CustomerId WHERE o.Id = @id", ("@id", order.OrderId));

        var ledger = await admin.Browser.GetHtmlAsync($"/admin/stock/ledger?search={sku}");

        var row = Regex.Match(ledger, "<tr data-entry=\"\\d+\" data-sku=\"" + sku + "\" data-delta=\"-4\">.*?</tr>", RegexOptions.Singleline).Value;
        Assert.NotEmpty(row);
        Assert.Contains(order.OrderNumber, row);
        Assert.Contains("Order placed", row);
        Assert.Contains("10 &rarr; 6", row);
        Assert.Contains(buyerEmail, row);

        var cancelled = await order.Buyer.SendAsync(HttpMethod.Post, $"/api/v1/orders/{order.OrderId}/cancel");
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        Assert.Equal(10, await StockOfAsync(variantId));

        var afterCancel = await admin.Browser.GetHtmlAsync($"/admin/stock/history/{variantId}");
        Assert.Contains("Order cancelled", afterCancel);
        Assert.Contains("data-delta=\"4\"", afterCancel);
        Assert.Contains("data-reconciled=\"true\"", afterCancel);
    }

    [Fact]
    public async Task The_ledger_filters_by_date_range_and_reason_and_pages_30_at_a_time()
    {
        var admin = await NewStockAdminAsync();
        var (variantId, sku) = await NewSingleAsync(stock: 10);
        var productId = await ProductIdOfAsync(variantId);
        var token = "bulk-" + Token();

        // 31 entries a day apart ending now, so the date filter has something to cut.
        await ExecuteSqlAsync(
            """
            INSERT INTO InventoryAdjustments (ProductId, VariantId, Delta, PreviousStock, NewStock, Reason, ActorId, OrderId, OccurredAtUtc)
            SELECT TOP 31 @product, @variant, 1, 0, 1, @reason, 'someone-gone', NULL,
                   DATEADD(day, -(ROW_NUMBER() OVER (ORDER BY object_id)) + 1, SYSUTCDATETIME())
            FROM sys.all_objects
            """,
            ("@product", productId), ("@variant", variantId), ("@reason", token));

        var first = await admin.Browser.GetHtmlAsync($"/admin/stock/ledger?reason={token}");
        var second = await admin.Browser.GetHtmlAsync($"/admin/stock/ledger?reason={token}&page=2");
        Assert.Equal(30, Regex.Matches(first, "data-entry=\"").Count);
        Assert.Equal(1, Regex.Matches(second, "data-entry=\"").Count);
        Assert.Contains("Showing 1-30 of 31", first);

        // An actor that is no user keeps the id it was recorded with.
        Assert.Contains("someone-gone", first);

        var today = AdminFormat.ToStoreDate(DateTime.UtcNow);
        var onlyToday = await admin.Browser.GetHtmlAsync($"/admin/stock/ledger?reason={token}&from={today:yyyy-MM-dd}&to={today:yyyy-MM-dd}");
        Assert.Equal(1, Regex.Matches(onlyToday, "data-entry=\"").Count);

        var lastThree = await admin.Browser.GetHtmlAsync($"/admin/stock/ledger?reason={token}&from={today.AddDays(-2):yyyy-MM-dd}");
        Assert.Equal(3, Regex.Matches(lastThree, "data-entry=\"").Count);

        var future = await admin.Browser.GetHtmlAsync($"/admin/stock/ledger?reason={token}&from={today.AddDays(1):yyyy-MM-dd}");
        Assert.Contains("data-empty=\"ledger\"", future);

        Assert.Contains("data-empty=\"ledger\"", await admin.Browser.GetHtmlAsync($"/admin/stock/ledger?search={sku}&reason=no-such-reason"));
    }

    [Fact]
    public async Task Only_a_post_with_the_antiforgery_token_changes_stock()
    {
        var admin = await NewStockAdminAsync();
        var (variantId, _) = await NewSingleAsync(stock: 12);
        var mark = await LedgerHighWaterAsync(variantId);

        // A link, an image tag or a prefetch can issue any GET: values in its query string change nothing.
        var get = await admin.Browser.GetAsync($"/admin/stock/adjust/{variantId}?Mode=delta&Delta=5&ReasonPreset=Stock%20received");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal(12, await StockOfAsync(variantId));

        // A forged post, without the token the page's form carries, is refused.
        var forged = await admin.Browser.Client.PostAsync(
            $"/admin/stock/adjust/{variantId}",
            new FormUrlEncodedContent(AdjustForm("delta", delta: "5")));
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);

        // The history and the ledger are read-only pages.
        var post = await admin.Browser.PostFormAsync($"/admin/stock/history/{variantId}", new { }, tokenPage: $"/admin/stock/adjust/{variantId}");
        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);

        Assert.Equal(12, await StockOfAsync(variantId));
        Assert.Empty(await LedgerSinceAsync(variantId, mark));
    }

    [Fact]
    public async Task An_unknown_variant_is_a_404_page_everywhere()
    {
        var admin = await NewStockAdminAsync();
        var (realId, _) = await NewSingleAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await admin.Browser.GetAsync("/admin/stock/adjust/no-such-variant")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.Browser.GetAsync("/admin/stock/history/no-such-variant")).StatusCode);

        var posted = await admin.Browser.PostFormAsync(
            "/admin/stock/adjust/no-such-variant", AdjustForm("delta", delta: "1"), tokenPage: $"/admin/stock/adjust/{realId}");
        Assert.Equal(HttpStatusCode.NotFound, posted.StatusCode);
        Assert.Equal(0, await ScalarAsync<int>("SELECT COUNT(*) FROM InventoryAdjustments WHERE VariantId = 'no-such-variant'"));
    }

    [Fact]
    public async Task The_stock_pages_need_an_administrator()
    {
        var (variantId, _) = await NewSingleAsync();
        var visitor = NewBrowser();

        foreach (var path in new[] { "/admin/stock", "/admin/stock/ledger", $"/admin/stock/history/{variantId}", $"/admin/stock/adjust/{variantId}" })
        {
            var response = await visitor.GetAsync(path);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.StartsWith("/admin/account/login", AdminBrowser.RedirectTarget(response));
        }
    }

    [Fact]
    public async Task The_pages_are_free_of_inline_script_and_external_code()
    {
        var admin = await NewStockAdminAsync();
        var (variantId, sku) = await NewSingleAsync();
        await admin.Browser.PostFormAsync($"/admin/stock/adjust/{variantId}", AdjustForm("delta", delta: "1"));

        var paths = new[]
        {
            "/admin/stock",
            $"/admin/stock?search={sku}&state=low&activeOnly=true&sort=sku",
            $"/admin/stock/adjust/{variantId}",
            $"/admin/stock/history/{variantId}",
            "/admin/stock/ledger",
            $"/admin/stock/ledger?search={sku}"
        };
        foreach (var path in paths)
        {
            HtmlAssert.CspClean(await admin.Browser.GetHtmlAsync(path), path);
        }

        // The refused-form page too.
        var refused = await admin.Browser.PostFormAsync($"/admin/stock/adjust/{variantId}", AdjustForm("delta", delta: "-999"));
        HtmlAssert.CspClean(await refused.Content.ReadAsStringAsync(), "refused adjust");
    }
}
