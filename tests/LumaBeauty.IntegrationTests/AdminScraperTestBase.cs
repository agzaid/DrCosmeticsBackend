using System.Net;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using LumaBeauty.IntegrationTests.Infrastructure;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// Shared arrangement for the price scraper tests: products made through the API, an administrator using the real
/// pages, and the other shops' pages scripted (the network is never touched).
/// </summary>
public abstract class AdminScraperTestBase : AdminAreaTestBase
{
    protected const string ListPage = "/admin/scraper";

    protected AdminScraperTestBase(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    protected sealed record Admin(AdminBrowser Browser, string UserId);

    protected sealed record Item(string ProductId, IReadOnlyDictionary<string, (string Id, string Sku)> Variants);

    /// <summary>Products that each hold exactly one variant: the variants by key, and the product each one belongs to.</summary>
    protected sealed record Shelf(
        IReadOnlyDictionary<string, string> ProductIds, IReadOnlyDictionary<string, (string Id, string Sku)> Variants);

    private sealed record Shared(Admin Admin, ApiSession Api);

    // Every sign-in counts against the sign-in rate limit, which a class of this size would exceed: one administrator
    // (for the pages) and one API session (to arrange products) serve all the tests of a host.
    private static readonly ConditionalWeakTable<LumaBeautyApiFixture, Task<Shared>> SharedByHost = new();

    private Task<Shared> SharedAsync() => SharedByHost.GetValue(Fixture, _ => CreateSharedAsync());

    private async Task<Shared> CreateSharedAsync()
    {
        var email = $"scraper-admin-{Guid.NewGuid():N}@example.com";
        var (userId, _, password) = await CreateUserAsync(email, admin: true);
        var browser = NewBrowser();
        await browser.SignInAsync(email, password);
        return new Shared(new Admin(browser, userId), await NewAdminAsync());
    }

    protected async Task<Admin> NewScraperAdminAsync()
    {
        var admin = (await SharedAsync()).Admin;

        // Notices wait for the next page; one a previous test left behind must not answer for this one.
        await admin.Browser.GetHtmlAsync($"{ListPage}?search=drain-notices");
        return admin;
    }

    protected static string Token() => Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();

    protected static string ShopUrl() => $"https://shop.example/p/{Guid.NewGuid():N}";

    protected static string Decode(string html) => WebUtility.HtmlDecode(html);

    /// <summary>
    /// One product whose variants are SCR-{token}-{key}, so a search for the token finds exactly them. A product has
    /// one price: every variant is saved at <paramref name="productPrice"/> (the first variant's price when null).
    /// Applying a competitor price to any variant moves them all, so tests that need variants to move independently
    /// use <see cref="NewShelfAsync"/>.
    /// </summary>
    protected async Task<Item> NewProductAsync(string token, decimal? productPrice, params (string Key, decimal Price)[] variants)
    {
        var price = productPrice ?? variants[0].Price;
        return await CreateScraperProductAsync(token, $"Serum {token}", price, variants.Select(variant => variant.Key).ToArray());
    }

    /// <summary>One product per entry, each with the single variant SCR-{token}-{key} and the given price.</summary>
    protected async Task<Shelf> NewShelfAsync(string token, params (string Key, decimal Price)[] products)
    {
        var productIds = new Dictionary<string, string>();
        var variants = new Dictionary<string, (string Id, string Sku)>();
        foreach (var (key, price) in products)
        {
            var item = await CreateScraperProductAsync(token, $"Serum {token} {key}", price, new[] { key });
            productIds[key] = item.ProductId;
            variants[key] = item.Variants[key];
        }

        return new Shelf(productIds, variants);
    }

    private async Task<Item> CreateScraperProductAsync(string token, string name, decimal price, string[] keys)
    {
        var api = (await SharedAsync()).Api;
        var payload = keys.Select(key => (object)new
        {
            id = (string?)null,
            sku = $"SCR-{token}-{key}",
            shadeName = new { en = $"Shade {key}", ar = $"درجة {key}" },
            shadeHex = "#aa5544",
            size = "8g",
            price,
            stock = 10,
            isActive = true
        }).ToArray();

        var product = await CreateProductAsync(api, name, price, payload);
        var ids = product["variants"]!.AsArray().ToDictionary(
            item => item!["sku"]!.GetValue<string>(), item => item!["id"]!.GetValue<string>());

        return new Item(
            product["id"]!.GetValue<string>(),
            keys.ToDictionary(key => key, key =>
            {
                var sku = $"SCR-{token}-{key}";
                return (ids[sku], sku);
            }));
    }

    protected Task<HttpResponseMessage> PostAsync(Admin admin, string path, object fields) =>
        admin.Browser.PostFormAsync(path, fields, tokenPage: ListPage);

    protected async Task LinkAsync(Admin admin, string variantId, string url)
    {
        var response = await PostAsync(admin, $"/admin/scraper/savelink/{variantId}", new { Url = url, Return = string.Empty });
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    }

    protected Task<HttpResponseMessage> CheckAsync(Admin admin, string variantId) =>
        PostAsync(admin, $"/admin/scraper/scrape/{variantId}", new { Return = string.Empty });

    protected Task<HttpResponseMessage> ApplyAsync(
        Admin admin, string variantId, string decrease = "0", string increase = "0") =>
        PostAsync(
            admin,
            $"/admin/scraper/apply/{variantId}",
            new { Decrease = decrease, Increase = increase, Return = string.Empty });

    /// <summary>Links the variant to a scripted page that shows <paramref name="price"/> and reads it once.</summary>
    protected async Task<string> LinkAndCheckAsync(
        Admin admin, string variantId, decimal price, string? currency = "EGP", string? title = "Test product")
    {
        var url = ShopUrl();
        Fixture.PriceFetcher.Page(url, price, currency, title: title);
        await LinkAsync(admin, variantId, url);
        Assert.Equal(HttpStatusCode.Redirect, (await CheckAsync(admin, variantId)).StatusCode);
        return url;
    }

    protected Task<decimal> VariantPriceAsync(string variantId) =>
        ScalarAsync<decimal>("SELECT Price FROM ProductVariants WHERE Id = @id", ("@id", variantId));

    protected Task<decimal> ProductPriceAsync(string productId) =>
        ScalarAsync<decimal>("SELECT Price FROM Products WHERE Id = @id", ("@id", productId));

    protected Task<int> ReadingCountAsync(string variantId) =>
        ScalarAsync<int>("SELECT COUNT(*) FROM CompetitorPrices WHERE VariantId = @id", ("@id", variantId));

    protected Task<int> LinkCountAsync(string variantId) =>
        ScalarAsync<int>("SELECT COUNT(*) FROM CompetitorLinks WHERE VariantId = @id", ("@id", variantId));

    protected static string RowOf(string html, string variantId)
    {
        var match = Regex.Match(html, $"<tr data-variant=\"{Regex.Escape(variantId)}\"[\\s\\S]*?</tr>");
        Assert.True(match.Success, $"The list has no row for variant {variantId}.");
        return Decode(match.Value);
    }

    protected static List<string> VariantOrder(string html) =>
        Regex.Matches(html, "<tr data-variant=\"([^\"]+)\"").Select(match => match.Groups[1].Value).ToList();

    protected async Task<string> ListAsync(Admin admin, string query) => await admin.Browser.GetHtmlAsync($"{ListPage}?{query}");
}
