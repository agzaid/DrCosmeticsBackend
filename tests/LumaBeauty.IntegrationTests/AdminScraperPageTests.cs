using System.Net;
using System.Text.Json.Nodes;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using LumaBeauty.Application.Administration;
using LumaBeauty.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// The price scraper pages: linking a variant to another shop's page, reading its price, comparing it with ours and
/// applying it. Everything is arranged through the API and asserted against the database and the rendered pages; the
/// other shops' pages are scripted (the network is never touched).
/// </summary>
public sealed class AdminScraperPageTests : AdminScraperTestBase
{
    public AdminScraperPageTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    // ------------------------------------------------------------------------------------------------- the list

    [Fact]
    public async Task The_list_compares_each_variant_with_the_other_shop_and_filters_and_sorts_by_what_it_found()
    {
        var admin = await NewScraperAdminAsync();
        var token = Token();
        // Each variant has its own product: a product has one price, so variants of one product would all show the same.
        var shelf = await NewShelfAsync(token, ("A", 100m), ("B", 200m), ("C", 300m), ("D", 400m));
        var (a, b, c, d) = (shelf.Variants["A"].Id, shelf.Variants["B"].Id, shelf.Variants["C"].Id, shelf.Variants["D"].Id);

        await LinkAndCheckAsync(admin, a, 90m);        // the other shop is cheaper by 10 %
        await LinkAndCheckAsync(admin, b, 250m);       // dearer by 25 %
        var refused = ShopUrl();
        Fixture.PriceFetcher.Fails(refused, PriceFetchStatus.Refused);
        await LinkAsync(admin, d, refused);
        await CheckAsync(admin, d);                    // linked, but the shop turned the check away

        var all = await ListAsync(admin, $"search={token}");
        Assert.Equal(new[] { a, b, c, d }, VariantOrder(all));

        var rowA = RowOf(all, a);
        Assert.Matches(@"data-field=""price"">\s*90\.00 EGP\s*<", rowA);
        Assert.Matches(@"data-field=""gap""[^>]*>-10\.0%<", rowA);
        Assert.Contains("badge-soft-danger", rowA);
        Assert.Contains("100.00 EGP", rowA);

        var rowB = RowOf(all, b);
        Assert.Matches(@"data-field=""gap""[^>]*>\+25\.0%<", rowB);
        Assert.Contains("badge-soft-success", rowB);

        var rowC = RowOf(all, c);
        Assert.Contains("Link a page to compare.", rowC);

        var rowD = RowOf(all, d);
        Assert.Contains("The shop refused the check", rowD);

        Assert.Equal(new[] { a, b, d }, VariantOrder(await ListAsync(admin, $"search={token}&state=linked")));
        Assert.Equal(new[] { c }, VariantOrder(await ListAsync(admin, $"search={token}&state=unlinked")));
        Assert.Equal(new[] { a }, VariantOrder(await ListAsync(admin, $"search={token}&state=cheaper")));
        Assert.Equal(new[] { b }, VariantOrder(await ListAsync(admin, $"search={token}&state=dearer")));
        Assert.Equal(new[] { d }, VariantOrder(await ListAsync(admin, $"search={token}&state=failed")));

        // Where we are dearest first; what cannot be compared goes last.
        Assert.Equal(new[] { a, b, c, d }, VariantOrder(await ListAsync(admin, $"search={token}&sort=gap")));
    }

    [Fact]
    public async Task A_price_in_another_currency_is_shown_as_it_was_read_and_never_compared_with_ours()
    {
        var admin = await NewScraperAdminAsync();
        var token = Token();
        var item = await NewProductAsync(token, null, ("A", 100m));
        var variant = item.Variants["A"].Id;

        await LinkAndCheckAsync(admin, variant, 12m, currency: "USD");

        var row = RowOf(await ListAsync(admin, $"search={token}"), variant);
        Assert.Matches(@"data-field=""price"">\s*12\.00 USD\s*<", row);
        Assert.Matches(@"data-field=""gap""[^>]*hidden", row);
        Assert.Empty(VariantOrder(await ListAsync(admin, $"search={token}&state=cheaper")));
    }

    // ------------------------------------------------------------------------------------------------ the link

    [Fact]
    public async Task A_link_is_saved_without_fragments_and_the_administrator_returns_to_the_same_filtered_list()
    {
        var admin = await NewScraperAdminAsync();
        var item = await NewProductAsync(Token(), null, ("A", 100m));
        var variant = item.Variants["A"].Id;
        var id = Guid.NewGuid().ToString("N");

        var response = await PostAsync(
            admin,
            $"/admin/scraper/savelink/{variant}",
            new { Url = $"  https://Shop.Example/p/{id}?size=200#reviews  ", Return = "state=unlinked&sort=gap&page=2" });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/admin/scraper?state=unlinked&sort=gap&page=2", AdminBrowser.RedirectTarget(response));
        Assert.Equal(
            $"https://shop.example/p/{id}?size=200",
            await ScalarAsync<string>("SELECT Url FROM CompetitorLinks WHERE VariantId = @id", ("@id", variant)));
        Assert.Contains("The link was saved", Decode(await admin.Browser.GetHtmlAsync(ListPage)));
    }

    [Theory]
    [InlineData("shop.example/p/1", "full web address")]
    [InlineData("ftp://shop.example/p/1", "Only http and https")]
    [InlineData("javascript:alert(1)", "Only http and https")]
    [InlineData("https://admin:secret@shop.example/p/1", "user name or password")]
    [InlineData("http://127.0.0.1/p/1", "private or internal network")]
    [InlineData("http://169.254.169.254/latest/meta-data/", "private or internal network")]
    [InlineData("http://10.0.0.5/admin", "private or internal network")]
    [InlineData("http://2130706433/", "private or internal network")]
    [InlineData("http://[::1]/p/1", "private or internal network")]
    [InlineData("http://localhost/p/1", "not a local or internal name")]
    [InlineData("http://intranet/p/1", "not a local or internal name")]
    [InlineData("http://printer.local/p/1", "not a local or internal name")]
    [InlineData("https://shop.example:8443/p/1", "standard web ports")]
    public async Task An_address_that_could_aim_the_server_at_its_own_network_is_refused_and_nothing_is_saved(
        string url, string expected)
    {
        var admin = await NewScraperAdminAsync();
        var item = await NewProductAsync(Token(), null, ("A", 100m));
        var variant = item.Variants["A"].Id;

        var response = await PostAsync(admin, $"/admin/scraper/savelink/{variant}", new { Url = url, Return = string.Empty });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains(expected, Decode(await admin.Browser.GetHtmlAsync(ListPage)));
        Assert.Equal(0, await LinkCountAsync(variant));
        Assert.DoesNotContain(Fixture.PriceFetcher.Requests, request => request.Contains("127.0.0.1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_blank_address_removes_the_link_and_keeps_the_prices_already_read()
    {
        var admin = await NewScraperAdminAsync();
        var item = await NewProductAsync(Token(), null, ("A", 100m));
        var variant = item.Variants["A"].Id;
        await LinkAndCheckAsync(admin, variant, 90m);

        var removed = await PostAsync(admin, $"/admin/scraper/savelink/{variant}", new { Url = "   ", Return = string.Empty });

        Assert.Equal(HttpStatusCode.Redirect, removed.StatusCode);
        Assert.Equal(0, await LinkCountAsync(variant));
        Assert.Equal(1, await ReadingCountAsync(variant));
        Assert.Contains("The link was removed", Decode(await admin.Browser.GetHtmlAsync(ListPage)));
    }

    [Fact]
    public async Task The_remove_button_removes_the_link_too()
    {
        var admin = await NewScraperAdminAsync();
        var item = await NewProductAsync(Token(), null, ("A", 100m));
        var variant = item.Variants["A"].Id;
        await LinkAndCheckAsync(admin, variant, 90m);

        var response = await PostAsync(admin, $"/admin/scraper/removelink/{variant}", new { Return = string.Empty });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(0, await LinkCountAsync(variant));
    }

    [Fact]
    public async Task Moving_the_link_starts_afresh_but_saving_the_same_address_again_changes_nothing()
    {
        var admin = await NewScraperAdminAsync();
        var token = Token();
        var item = await NewProductAsync(token, null, ("A", 100m));
        var variant = item.Variants["A"].Id;
        var first = await LinkAndCheckAsync(admin, variant, 90m);
        var readingId = await ScalarAsync<long>("SELECT LastPriceId FROM CompetitorLinks WHERE VariantId = @id", ("@id", variant));

        await LinkAsync(admin, variant, first);
        Assert.Equal(readingId, await ScalarAsync<long>("SELECT LastPriceId FROM CompetitorLinks WHERE VariantId = @id", ("@id", variant)));

        var second = ShopUrl();
        await LinkAsync(admin, variant, second);

        // What was read from the old page says nothing about the new one: the link forgets it, the history keeps it.
        Assert.Null(await ScalarAsync<long?>("SELECT LastPriceId FROM CompetitorLinks WHERE VariantId = @id", ("@id", variant)));
        Assert.Null(await ScalarAsync<DateTime?>("SELECT LastCheckedAtUtc FROM CompetitorLinks WHERE VariantId = @id", ("@id", variant)));
        Assert.Equal(1, await ReadingCountAsync(variant));
        var row = RowOf(await ListAsync(admin, $"search={token}"), variant);
        Assert.Contains("Not checked yet.", row);
    }

    [Fact]
    public async Task A_link_for_a_variant_that_does_not_exist_is_a_404()
    {
        var admin = await NewScraperAdminAsync();

        var response = await PostAsync(admin, "/admin/scraper/savelink/no-such-variant", new { Url = ShopUrl(), Return = string.Empty });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // --------------------------------------------------------------------------------------------- checking a page

    [Fact]
    public async Task Checking_a_page_records_what_it_shows_and_points_the_link_at_it()
    {
        var admin = await NewScraperAdminAsync();
        var token = Token();
        var item = await NewProductAsync(token, null, ("A", 100m));
        var (variant, sku) = item.Variants["A"];

        var url = await LinkAndCheckAsync(admin, variant, 90m, title: "Nivea Soft 200 ml");

        var readingId = await ScalarAsync<long>("SELECT Id FROM CompetitorPrices WHERE VariantId = @id", ("@id", variant));
        Assert.Equal(90m, await ScalarAsync<decimal>("SELECT Price FROM CompetitorPrices WHERE Id = @id", ("@id", readingId)));
        Assert.Equal("EGP", await ScalarAsync<string>("SELECT Currency FROM CompetitorPrices WHERE Id = @id", ("@id", readingId)));
        Assert.Equal("json-ld", await ScalarAsync<string>("SELECT Strategy FROM CompetitorPrices WHERE Id = @id", ("@id", readingId)));
        Assert.Equal("http", await ScalarAsync<string>("SELECT Engine FROM CompetitorPrices WHERE Id = @id", ("@id", readingId)));
        Assert.Equal("Nivea Soft 200 ml", await ScalarAsync<string>("SELECT PageTitle FROM CompetitorPrices WHERE Id = @id", ("@id", readingId)));
        Assert.Equal(FakePriceFetcher.Key(url), await ScalarAsync<string>("SELECT Url FROM CompetitorPrices WHERE Id = @id", ("@id", readingId)));

        Assert.Equal(readingId, await ScalarAsync<long>("SELECT LastPriceId FROM CompetitorLinks WHERE VariantId = @id", ("@id", variant)));
        Assert.Null(await ScalarAsync<string?>("SELECT LastError FROM CompetitorLinks WHERE VariantId = @id", ("@id", variant)));
        var checkedAt = DateTime.SpecifyKind(
            await ScalarAsync<DateTime>("SELECT LastCheckedAtUtc FROM CompetitorLinks WHERE VariantId = @id", ("@id", variant)),
            DateTimeKind.Utc);
        Assert.InRange(DateTime.UtcNow - checkedAt, TimeSpan.FromSeconds(-5), TimeSpan.FromMinutes(1));

        var page = Decode(await admin.Browser.GetHtmlAsync($"{ListPage}?search={token}"));
        Assert.Contains($"{sku}: Read 90.00 EGP.", page);
        Assert.Contains("Nivea Soft 200 ml", RowOf(page, variant));
    }

    [Fact]
    public async Task Every_check_adds_a_reading_and_a_failed_check_keeps_the_last_good_one_and_says_why()
    {
        var admin = await NewScraperAdminAsync();
        var token = Token();
        var item = await NewProductAsync(token, null, ("A", 100m));
        var variant = item.Variants["A"].Id;
        var url = await LinkAndCheckAsync(admin, variant, 90m);

        Fixture.PriceFetcher.Page(url, 95m);
        await CheckAsync(admin, variant);
        Assert.Equal(2, await ReadingCountAsync(variant));
        var newest = await ScalarAsync<long>("SELECT MAX(Id) FROM CompetitorPrices WHERE VariantId = @id", ("@id", variant));
        Assert.Equal(newest, await ScalarAsync<long>("SELECT LastPriceId FROM CompetitorLinks WHERE VariantId = @id", ("@id", variant)));

        Fixture.PriceFetcher.Fails(url, PriceFetchStatus.NoPrice);
        var failed = await CheckAsync(admin, variant);

        Assert.Equal(HttpStatusCode.Redirect, failed.StatusCode);
        Assert.Equal(2, await ReadingCountAsync(variant));
        Assert.Equal(newest, await ScalarAsync<long>("SELECT LastPriceId FROM CompetitorLinks WHERE VariantId = @id", ("@id", variant)));
        Assert.Contains(
            "No price was found on that page",
            await ScalarAsync<string>("SELECT LastError FROM CompetitorLinks WHERE VariantId = @id", ("@id", variant)));

        var page = Decode(await admin.Browser.GetHtmlAsync($"{ListPage}?search={token}"));
        var row = RowOf(page, variant);
        Assert.Matches(@"data-field=""price"">\s*95\.00 EGP\s*<", row);
        Assert.Matches(@"data-field=""error"">[^<]*No price was found", row);
    }

    [Theory]
    [InlineData(PriceFetchStatus.Blocked, "private or internal network")]
    [InlineData(PriceFetchStatus.Refused, "refused the check")]
    [InlineData(PriceFetchStatus.NotFound, "does not exist any more")]
    [InlineData(PriceFetchStatus.Unreachable, "could not be reached")]
    [InlineData(PriceFetchStatus.TimedOut, "took too long")]
    [InlineData(PriceFetchStatus.TooLarge, "too large")]
    [InlineData(PriceFetchStatus.NotAPage, "does not lead to a web page")]
    [InlineData(PriceFetchStatus.Failed, "check failed")]
    public async Task Each_way_a_check_can_end_is_explained_on_the_page(PriceFetchStatus status, string expected)
    {
        var admin = await NewScraperAdminAsync();
        var token = Token();
        var item = await NewProductAsync(token, null, ("A", 100m));
        var variant = item.Variants["A"].Id;
        var url = ShopUrl();
        Fixture.PriceFetcher.Fails(url, status);
        await LinkAsync(admin, variant, url);

        await CheckAsync(admin, variant);

        Assert.Equal(0, await ReadingCountAsync(variant));
        Assert.Contains(expected, Decode(await admin.Browser.GetHtmlAsync($"{ListPage}?search={token}")));
    }

    [Fact]
    public async Task A_price_that_is_not_a_believable_price_is_recorded_as_no_price()
    {
        var admin = await NewScraperAdminAsync();
        var item = await NewProductAsync(Token(), null, ("A", 100m));
        var variant = item.Variants["A"].Id;
        var url = ShopUrl();
        Fixture.PriceFetcher.Page(url, 5_000_000m);
        await LinkAsync(admin, variant, url);

        await CheckAsync(admin, variant);

        Assert.Equal(0, await ReadingCountAsync(variant));
        Assert.Contains("No price was found", await ScalarAsync<string>("SELECT LastError FROM CompetitorLinks WHERE VariantId = @id", ("@id", variant)));
    }

    [Fact]
    public async Task What_a_page_says_about_itself_is_cut_and_a_missing_currency_is_kept_as_unknown()
    {
        var admin = await NewScraperAdminAsync();
        var item = await NewProductAsync(Token(), null, ("A", 100m));
        var variant = item.Variants["A"].Id;

        await LinkAndCheckAsync(admin, variant, 90m, currency: null, title: new string('x', 500));

        Assert.Equal(200, (await ScalarAsync<string>("SELECT PageTitle FROM CompetitorPrices WHERE VariantId = @id", ("@id", variant))).Length);
        Assert.Null(await ScalarAsync<string?>("SELECT Currency FROM CompetitorPrices WHERE VariantId = @id", ("@id", variant)));
    }

    [Fact]
    public async Task The_page_script_gets_the_words_to_show_as_json_and_a_form_post_gets_a_redirect()
    {
        var admin = await NewScraperAdminAsync();
        var item = await NewProductAsync(Token(), null, ("A", 100m));
        var variant = item.Variants["A"].Id;
        var url = ShopUrl();
        Fixture.PriceFetcher.Page(url, 90m, title: "Nivea Soft 200 ml");
        await LinkAsync(admin, variant, url);

        var response = await admin.Browser.PostJsonAsync($"/admin/scraper/scrape/{variant}", new { }, tokenPage: ListPage);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType!.MediaType);
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.True(json["found"]!.GetValue<bool>());
        Assert.Equal("90.00 EGP", json["priceText"]!.GetValue<string>());
        Assert.Equal("-10.0%", json["gapText"]!.GetValue<string>());
        Assert.Equal("danger", json["gapTone"]!.GetValue<string>());
        Assert.Equal("Nivea Soft 200 ml", json["title"]!.GetValue<string>());
        Assert.True(json["canApply"]!.GetValue<bool>());
        Assert.Null(json["errorText"]);

        Fixture.PriceFetcher.Fails(url, PriceFetchStatus.Refused);
        var refused = JsonNode.Parse(await (await admin.Browser.PostJsonAsync($"/admin/scraper/scrape/{variant}", new { }, ListPage)).Content.ReadAsStringAsync())!;
        Assert.False(refused["found"]!.GetValue<bool>());
        Assert.Contains("refused the check", refused["errorText"]!.GetValue<string>());
        Assert.Equal("90.00 EGP", refused["priceText"]!.GetValue<string>());
    }

    [Fact]
    public async Task Checking_a_variant_with_no_link_is_a_404_for_a_form_and_for_the_script()
    {
        var admin = await NewScraperAdminAsync();
        var item = await NewProductAsync(Token(), null, ("A", 100m));
        var variant = item.Variants["A"].Id;

        Assert.Equal(HttpStatusCode.NotFound, (await CheckAsync(admin, variant)).StatusCode);

        var script = await admin.Browser.PostJsonAsync($"/admin/scraper/scrape/{variant}", new { }, ListPage);
        Assert.Equal(HttpStatusCode.NotFound, script.StatusCode);
        Assert.Contains("not linked", await script.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_addresses_the_page_hands_its_script_lead_to_the_actions_the_script_calls()
    {
        // The script asks "<data-scrape-url>/<variant id>" and "<data-targets-url>". The page's own markup is the
        // contract, so the test follows it exactly as the script does: a lowercased placeholder once sent every check
        // of the real page to the wrong id, and no test that built its own addresses could see it.
        var admin = await NewScraperAdminAsync();
        var token = Token();
        var item = await NewProductAsync(token, null, ("A", 100m));
        var variant = item.Variants["A"].Id;
        var url = ShopUrl();
        Fixture.PriceFetcher.Page(url, 90m);
        await LinkAsync(admin, variant, url);

        var html = await ListAsync(admin, $"search={token}");
        string Attribute(string name) => Decode(Regex.Match(html, $"data-{name}=\"([^\"]+)\"").Groups[1].Value);

        var check = await admin.Browser.PostJsonAsync($"{Attribute("scrape-url")}/{Uri.EscapeDataString(variant)}", new { }, ListPage);
        Assert.Equal(HttpStatusCode.OK, check.StatusCode);
        Assert.True(JsonNode.Parse(await check.Content.ReadAsStringAsync())!["found"]!.GetValue<bool>());

        var targets = await admin.Browser.GetAsync(Attribute("targets-url"));
        Assert.Equal(HttpStatusCode.OK, targets.StatusCode);
        Assert.Contains(variant, await targets.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_link_moved_while_its_page_was_being_read_gets_no_reading_from_the_old_address()
    {
        var admin = await NewScraperAdminAsync();
        var item = await NewProductAsync(Token(), null, ("A", 100m));
        var variant = item.Variants["A"].Id;
        var old = ShopUrl();
        var moved = ShopUrl();
        Fixture.PriceFetcher.During(old, () => LinkAsync(admin, variant, moved), 90m);
        await LinkAsync(admin, variant, old);

        var response = await admin.Browser.PostJsonAsync($"/admin/scraper/scrape/{variant}", new { }, ListPage);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(0, await ReadingCountAsync(variant));
        Assert.Equal(FakePriceFetcher.Key(moved), await ScalarAsync<string>("SELECT Url FROM CompetitorLinks WHERE VariantId = @id", ("@id", variant)));
    }

    [Fact]
    public async Task Reading_a_page_is_a_post_behind_the_antiforgery_token_never_a_get()
    {
        var admin = await NewScraperAdminAsync();
        var item = await NewProductAsync(Token(), null, ("A", 100m));
        var variant = item.Variants["A"].Id;
        var url = ShopUrl();
        Fixture.PriceFetcher.Page(url, 90m);
        await LinkAsync(admin, variant, url);

        var viaGet = await admin.Browser.GetAsync($"/admin/scraper/scrape/{variant}");
        var viaForgery = await admin.Browser.Client.PostAsync(
            $"/admin/scraper/scrape/{variant}", new FormUrlEncodedContent(new Dictionary<string, string>()));
        var applyForgery = await admin.Browser.Client.PostAsync(
            $"/admin/scraper/apply/{variant}", new FormUrlEncodedContent(new Dictionary<string, string> { ["Decrease"] = "0" }));

        Assert.True(viaGet.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed);
        Assert.Equal(HttpStatusCode.BadRequest, viaForgery.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, applyForgery.StatusCode);
        Assert.DoesNotContain(Fixture.PriceFetcher.Requests, request => request == FakePriceFetcher.Key(url));
        Assert.Equal(0, await ReadingCountAsync(variant));
    }

    // ------------------------------------------------------------------------------------------------- applying

    [Fact]
    public async Task Applying_sets_the_variants_price_to_the_other_shops_less_the_reduction_and_traces_it()
    {
        var admin = await NewScraperAdminAsync();
        var item = await NewProductAsync(Token(), null, ("A", 100m));
        var (variant, sku) = item.Variants["A"];
        await LinkAndCheckAsync(admin, variant, 90m);

        var response = await ApplyAsync(admin, variant, decrease: "5");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(85m, await VariantPriceAsync(variant));
        Assert.Contains($"{sku} now costs 85.00 EGP (it was 100.00 EGP)", Decode(await admin.Browser.GetHtmlAsync(ListPage)));

        // The reading says what was set, when and by whom.
        Assert.Equal(85m, await ScalarAsync<decimal>("SELECT AppliedPrice FROM CompetitorPrices WHERE VariantId = @id", ("@id", variant)));
        Assert.Equal(admin.UserId, await ScalarAsync<string>("SELECT AppliedBy FROM CompetitorPrices WHERE VariantId = @id", ("@id", variant)));
        var appliedAt = DateTime.SpecifyKind(
            await ScalarAsync<DateTime>("SELECT AppliedAtUtc FROM CompetitorPrices WHERE VariantId = @id", ("@id", variant)), DateTimeKind.Utc);
        Assert.InRange(DateTime.UtcNow - appliedAt, TimeSpan.FromSeconds(-5), TimeSpan.FromMinutes(1));

        // The storefront charges it.
        var shown = await ApiSession.ReadJsonAsync(await NewSession().Client.GetAsync($"/api/v1/products/{item.ProductId}"));
        var storefront = shown["product"]!["variants"]!.AsArray().Single(entry => entry!["id"]!.GetValue<string>() == variant);
        Assert.Equal(85m, (decimal)storefront!["price"]!);
    }

    [Fact]
    public async Task The_reduction_is_taken_off_exactly_and_the_result_is_rounded_to_cents()
    {
        var admin = await NewScraperAdminAsync();
        var item = await NewProductAsync(Token(), null, ("A", 100m));
        var variant = item.Variants["A"].Id;
        await LinkAndCheckAsync(admin, variant, 90m);

        await ApplyAsync(admin, variant, decrease: "0.333");

        Assert.Equal(89.67m, await VariantPriceAsync(variant));
    }

    [Fact]
    public async Task An_increase_is_added_to_the_scraped_price_and_combines_with_a_reduction()
    {
        var admin = await NewScraperAdminAsync();
        var item = await NewProductAsync(Token(), null, ("A", 100m));
        var variant = item.Variants["A"].Id;
        await LinkAndCheckAsync(admin, variant, 90m);

        await ApplyAsync(admin, variant, decrease: "2", increase: "7.333");

        Assert.Equal(95.33m, await VariantPriceAsync(variant));
    }

    [Fact]
    public async Task Applying_a_price_to_one_variant_moves_the_product_and_every_sibling_variant()
    {
        var admin = await NewScraperAdminAsync();
        var item = await NewProductAsync(Token(), productPrice: 100m, ("A", 100m), ("B", 100m), ("C", 100m));
        var (a, b, c) = (item.Variants["A"].Id, item.Variants["B"].Id, item.Variants["C"].Id);

        await LinkAndCheckAsync(admin, b, 80m);
        await ApplyAsync(admin, b);

        Assert.Equal(80m, await ProductPriceAsync(item.ProductId));
        Assert.Equal(new[] { 80m, 80m, 80m }, new[] { await VariantPriceAsync(a), await VariantPriceAsync(b), await VariantPriceAsync(c) });

        // A later reading of another variant of the same product moves them all again.
        await LinkAndCheckAsync(admin, c, 120m);
        await ApplyAsync(admin, c);

        Assert.Equal(120m, await ProductPriceAsync(item.ProductId));
        Assert.Equal(new[] { 120m, 120m, 120m }, new[] { await VariantPriceAsync(a), await VariantPriceAsync(b), await VariantPriceAsync(c) });
    }

    [Fact]
    public async Task Applying_the_same_reading_again_changes_nothing_and_says_so()
    {
        var admin = await NewScraperAdminAsync();
        var item = await NewProductAsync(Token(), null, ("A", 100m));
        var (variant, sku) = item.Variants["A"];
        await LinkAndCheckAsync(admin, variant, 90m);
        await ApplyAsync(admin, variant);
        var versionAfterFirst = await RowVersionOfAsync(variant);

        await ApplyAsync(admin, variant);

        Assert.Equal(90m, await VariantPriceAsync(variant));
        Assert.Equal(versionAfterFirst, await RowVersionOfAsync(variant));
        Assert.Contains($"{sku} already costs 90.00 EGP", Decode(await admin.Browser.GetHtmlAsync(ListPage)));
    }

    [Theory]
    [InlineData("none", "There is no price from the other shop yet")]
    [InlineData("usd", "in USD, not EGP")]
    [InlineData("unknown", "does not say which currency")]
    [InlineData("stale", "days ago")]
    public async Task A_reading_that_cannot_be_trusted_is_not_applied(string kind, string expected)
    {
        var admin = await NewScraperAdminAsync();
        var item = await NewProductAsync(Token(), null, ("A", 100m));
        var variant = item.Variants["A"].Id;

        if (kind == "none")
        {
            await LinkAsync(admin, variant, ShopUrl());
        }
        else
        {
            await LinkAndCheckAsync(admin, variant, 90m, currency: kind switch { "usd" => "USD", "unknown" => null, _ => "EGP" });
        }

        if (kind == "stale")
        {
            await ExecuteSqlAsync(
                "UPDATE CompetitorPrices SET ReadAtUtc = DATEADD(DAY, -8, SYSUTCDATETIME()) WHERE VariantId = @id", ("@id", variant));
        }

        var response = await ApplyAsync(admin, variant);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(100m, await VariantPriceAsync(variant));
        Assert.Contains(expected, Decode(await admin.Browser.GetHtmlAsync(ListPage)));
        Assert.Equal(0, await ScalarAsync<int>("SELECT COUNT(*) FROM CompetitorPrices WHERE VariantId = @id AND AppliedAtUtc IS NOT NULL", ("@id", variant)));
    }

    [Theory]
    [InlineData("90", "The price would be 0.00")]
    [InlineData("95", "The price would be -5.00")]
    [InlineData("-1", "between 0 and 1,000,000")]
    [InlineData("1000001", "between 0 and 1,000,000")]
    [InlineData("abc", "as a number of pounds")]
    public async Task A_reduction_that_would_make_no_price_is_refused(string decrease, string expected)
    {
        var admin = await NewScraperAdminAsync();
        var item = await NewProductAsync(Token(), null, ("A", 100m));
        var variant = item.Variants["A"].Id;
        await LinkAndCheckAsync(admin, variant, 90m);

        var response = await ApplyAsync(admin, variant, decrease);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(100m, await VariantPriceAsync(variant));
        Assert.Contains(expected, Decode(await admin.Browser.GetHtmlAsync(ListPage)));
    }

    [Fact]
    public async Task A_price_changed_by_someone_else_meanwhile_is_not_overwritten()
    {
        var admin = await NewScraperAdminAsync();
        var item = await NewProductAsync(Token(), null, ("A", 100m));
        var variant = item.Variants["A"].Id;
        await LinkAndCheckAsync(admin, variant, 90m);

        // The save finds the variant's row changed since the page loaded it: the way a lost race looks from here.
        Fixture.Faults.Reset();
        admin.Browser.Client.DefaultRequestHeaders.Add(FaultPlan.OperationHeader, "apply-race");
        var rule = Fixture.Faults.Arm(
            FaultPhase.CommandExecuting,
            () => new DbUpdateConcurrencyException("simulated lost race"),
            operation: "apply-race",
            commandContains: "UPDATE [ProductVariants]");

        try
        {
            var response = await ApplyAsync(admin, variant);

            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal(1, rule.Fired);
            Assert.Equal(100m, await VariantPriceAsync(variant));
            Assert.Equal(0, await ScalarAsync<int>("SELECT COUNT(*) FROM CompetitorPrices WHERE VariantId = @id AND AppliedAtUtc IS NOT NULL", ("@id", variant)));
            Assert.Contains("changed by someone else", Decode(await admin.Browser.GetHtmlAsync(ListPage)));
        }
        finally
        {
            admin.Browser.Client.DefaultRequestHeaders.Remove(FaultPlan.OperationHeader);
            Fixture.Faults.Reset();
        }
    }

    // ----------------------------------------------------------------------------------- history and the targets

    [Fact]
    public async Task The_history_lists_every_reading_newest_first_with_what_was_applied()
    {
        var admin = await NewScraperAdminAsync();
        var item = await NewProductAsync(Token(), null, ("A", 100m));
        var variant = item.Variants["A"].Id;
        var url = await LinkAndCheckAsync(admin, variant, 90m, title: "First look");
        Fixture.PriceFetcher.Page(url, 95m, title: "Second look");
        await CheckAsync(admin, variant);
        await ApplyAsync(admin, variant, decrease: "5");

        var html = Decode(await admin.Browser.GetHtmlAsync($"/admin/scraper/history/{variant}?state=linked"));

        Assert.True(html.IndexOf("Second look", StringComparison.Ordinal) < html.IndexOf("First look", StringComparison.Ordinal));
        Assert.Equal(2, Regex.Matches(html, "<tr data-reading=").Count);
        Assert.Contains("90.00 EGP", html);
        Assert.Contains("95.00 EGP", html);
        Assert.Contains("90.00 EGP</span>", html);   // applied as 95 - 5
        Assert.Contains("/admin/scraper?state=linked", html);
    }

    [Fact]
    public async Task The_history_of_a_variant_never_checked_says_so_and_an_unknown_variant_is_a_404()
    {
        var admin = await NewScraperAdminAsync();
        var item = await NewProductAsync(Token(), null, ("A", 100m));

        var empty = await admin.Browser.GetHtmlAsync($"/admin/scraper/history/{item.Variants["A"].Id}");
        Assert.Contains("data-empty=\"history\"", empty);

        Assert.Equal(HttpStatusCode.NotFound, (await admin.Browser.GetAsync("/admin/scraper/history/no-such-variant")).StatusCode);
    }

    [Fact]
    public async Task The_check_all_list_holds_the_linked_variants_of_live_products_least_recently_checked_first()
    {
        var admin = await NewScraperAdminAsync();
        var token = Token();
        var item = await NewProductAsync(token, null, ("A", 100m), ("B", 100m), ("C", 100m), ("D", 100m));
        var (a, b, c, d) = (item.Variants["A"], item.Variants["B"], item.Variants["C"], item.Variants["D"]);

        await LinkAndCheckAsync(admin, a.Id, 90m);                       // checked now
        await LinkAsync(admin, b.Id, ShopUrl());                         // never checked
        // C has no link at all.
        var archivedItem = await NewProductAsync(Token(), null, ("A", 100m));
        var archived = archivedItem.Variants["A"].Id;
        await LinkAsync(admin, archived, ShopUrl());
        await ExecuteSqlAsync("UPDATE Products SET Status = 'Archived' WHERE Id = @id", ("@id", archivedItem.ProductId));

        var response = await admin.Browser.GetAsync("/admin/scraper/targets");
        var targets = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsArray()
            .Select(target => (Id: target!["variantId"]!.GetValue<string>(), Label: target["label"]!.GetValue<string>()))
            .Where(target => target.Label.StartsWith($"SCR-{token}", StringComparison.Ordinal) || target.Id == archived)
            .ToList();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new[] { (b.Id, b.Sku), (a.Id, a.Sku) }, targets);
        Assert.DoesNotContain(targets, target => target.Id == c.Id || target.Id == d.Id || target.Id == archived);
    }

    [Fact]
    public async Task The_pages_are_free_of_inline_script_and_every_asset_they_load_is_served()
    {
        var admin = await NewScraperAdminAsync();
        var token = Token();
        var item = await NewProductAsync(token, null, ("A", 100m), ("B", 100m));
        var (read, refused) = (item.Variants["A"].Id, item.Variants["B"].Id);
        await LinkAndCheckAsync(admin, read, 90m);
        var turnedAway = ShopUrl();
        Fixture.PriceFetcher.Fails(turnedAway, PriceFetchStatus.Refused);
        await LinkAsync(admin, refused, turnedAway);
        await CheckAsync(admin, refused);

        // The page's own script and style are what make it work; one that is missing leaves a dead page.
        foreach (var path in new[] { $"{ListPage}?search={token}", $"/admin/scraper/history/{read}", $"/admin/scraper/history/{refused}" })
        {
            var html = await admin.Browser.GetHtmlAsync(path);
            HtmlAssert.CspClean(html, path);

            var assets = Regex.Matches(html, "(?:src|href)=\"(/admin-assets/[^\"]+)\"").Select(match => match.Groups[1].Value).ToList();
            Assert.Contains(assets, asset => asset.Contains("/css/pages/scraper.css", StringComparison.Ordinal));
            foreach (var asset in assets)
            {
                var served = await admin.Browser.GetAsync(asset);
                Assert.True(served.StatusCode == HttpStatusCode.OK, $"{path} references {asset}, which answered {(int)served.StatusCode}.");
            }
        }

        var list = await admin.Browser.GetHtmlAsync($"{ListPage}?search={token}");
        Assert.Contains("/js/pages/scraper.js", list);
    }

    // ------------------------------------------------------------------------------------------------ the data

    [Fact]
    public async Task Removing_a_variant_removes_its_link_and_every_reading_with_it()
    {
        var admin = await NewScraperAdminAsync();
        var item = await NewProductAsync(Token(), null, ("A", 100m), ("B", 100m));
        var variant = item.Variants["A"].Id;
        var url = await LinkAndCheckAsync(admin, variant, 90m);
        Fixture.PriceFetcher.Page(url, 91m);
        await CheckAsync(admin, variant);
        Assert.Equal(2, await ReadingCountAsync(variant));

        await ExecuteSqlAsync("DELETE FROM ProductVariants WHERE Id = @id", ("@id", variant));

        Assert.Equal(0, await LinkCountAsync(variant));
        Assert.Equal(0, await ReadingCountAsync(variant));
    }

    [Theory]
    [InlineData("Price", "0")]
    [InlineData("Price", "-3")]
    [InlineData("Currency", "'EG'")]
    public async Task The_database_itself_refuses_a_reading_that_is_not_a_price(string column, string value)
    {
        var item = await NewProductAsync(Token(), null, ("A", 100m));
        var variant = item.Variants["A"].Id;
        var price = column == "Price" ? value : "50";
        var currency = column == "Currency" ? value : "'EGP'";

        var failure = await Assert.ThrowsAnyAsync<Exception>(() => ExecuteSqlAsync(
            $"INSERT INTO CompetitorPrices (VariantId, Url, Price, Currency, Strategy, Engine, ReadAtUtc) VALUES (@id, N'https://shop.example/p', {price}, {currency}, 'meta', 'http', SYSUTCDATETIME())",
            ("@id", variant)));

        Assert.Contains("CK_CompetitorPrices", failure.Message);
    }

    [Fact]
    public async Task The_database_refuses_half_an_applied_note()
    {
        var item = await NewProductAsync(Token(), null, ("A", 100m));
        var variant = item.Variants["A"].Id;

        var failure = await Assert.ThrowsAnyAsync<Exception>(() => ExecuteSqlAsync(
            "INSERT INTO CompetitorPrices (VariantId, Url, Price, Strategy, Engine, ReadAtUtc, AppliedPrice) VALUES (@id, N'https://shop.example/p', 50, 'meta', 'http', SYSUTCDATETIME(), 40)",
            ("@id", variant)));

        Assert.Contains("CK_CompetitorPrices_Applied", failure.Message);
    }
}
