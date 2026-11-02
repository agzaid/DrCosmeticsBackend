using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// A-05 / RF-3 / A-02: the five sort values order the whole result set (not just the visible page) with an
/// <c>Id ASC</c> tie-break, are repeatable, and the three home strips the SPA requests are correct even when
/// the featured/best-seller/newest product would sit on a late page under another ordering.
/// </summary>
public sealed class CatalogSortingTests : CatalogTestBase
{
    private const string List = "/api/v1/products?";

    private static readonly DateTime Base = new(2098, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public CatalogSortingTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private async Task EnsureFixtureAsync()
    {
        if (await ProductExistsAsync("srt-000"))
        {
            return;
        }

        var specs = new List<ProductSpec>();

        // 40 products engineered for ties on every sort key: price (4 values), created-at (3 values),
        // rating (4 values), plus assorted featured / best-seller flags.
        for (var i = 0; i < 40; i++)
        {
            var price = 100m + (i % 4) * 10m;
            specs.Add(new ProductSpec
            {
                Id = $"srt-{i:D3}",
                NameEn = $"Sort fixture {i:D3}",
                Price = price,
                Rating = 3.5m + (i % 4) * 0.25m,
                IsFeatured = i % 5 == 0,
                IsBestSeller = i % 3 == 0,
                CreatedAtUtc = Base.AddHours(i % 3),
                Variants = new[] { new VariantSpec($"srt-{i:D3}-v", $"SRT-{i:D3}", price, 10) }
            });
        }

        // The cheapest *active* variant decides the price sort, not the product price or an inactive variant.
        specs.Add(new ProductSpec
        {
            Id = "srt-variant-probe",
            NameEn = "Variant price probe",
            Price = 50m,
            Rating = 4m,
            CreatedAtUtc = Base,
            Variants = new[]
            {
                new VariantSpec("srt-variant-probe-cheap-inactive", "SRT-PROBE-1", 10m, 5, IsActive: false),
                new VariantSpec("srt-variant-probe-active", "SRT-PROBE-2", 125m, 5)
            }
        });

        // Extremes that default ordering puts on a late page.
        specs.Add(new ProductSpec
        {
            Id = "srt-cheapest", NameEn = "Cheapest", Price = 1m, CreatedAtUtc = Base.AddYears(-5),
            Variants = new[] { new VariantSpec("srt-cheapest-v", "SRT-CHEAPEST", 1m, 5) }
        });
        specs.Add(new ProductSpec
        {
            Id = "srt-priciest", NameEn = "Priciest", Price = 99999m, CreatedAtUtc = Base.AddYears(-5),
            Variants = new[] { new VariantSpec("srt-priciest-v", "SRT-PRICIEST", 99999m, 5) }
        });

        // Home strips: featured+best-seller / best-seller / new, each priced above everything else so
        // priceAsc pushes them to the last page.
        specs.Add(new ProductSpec
        {
            Id = "astrip-featured", NameEn = "Strip featured", Price = 9000m, Rating = 4m,
            IsFeatured = true, IsBestSeller = true, CreatedAtUtc = new DateTime(2099, 6, 2, 0, 0, 0, DateTimeKind.Utc),
            Variants = new[] { new VariantSpec("astrip-featured-v", "STRIP-F", 9000m, 5) }
        });
        specs.Add(new ProductSpec
        {
            Id = "astrip-best", NameEn = "Strip best seller", Price = 9001m, Rating = 5m,
            IsBestSeller = true, CreatedAtUtc = new DateTime(2099, 6, 1, 0, 0, 0, DateTimeKind.Utc),
            Variants = new[] { new VariantSpec("astrip-best-v", "STRIP-B", 9001m, 5) }
        });
        specs.Add(new ProductSpec
        {
            Id = "astrip-new", NameEn = "Strip new arrival", Price = 9002m, Rating = 1m,
            IsNewArrival = true, CreatedAtUtc = new DateTime(2099, 6, 3, 0, 0, 0, DateTimeKind.Utc),
            Variants = new[] { new VariantSpec("astrip-new-v", "STRIP-N", 9002m, 5) }
        });

        await AddProductsAsync(specs);
    }

    private static DateTime Created(JsonNode product) =>
        DateTime.Parse(product["createdAt"]!.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static bool Flag(JsonNode product, string name) => product[name]!.GetValue<bool>();

    private static IEnumerable<JsonNode> Expected(IEnumerable<JsonNode> catalog, string sort)
    {
        // Independent oracle straight from the contract table; ids compare ordinally (all fixture ids are
        // lower-case ASCII with a single hyphen, so ordinal and the database collation agree).
        var ids = StringComparer.Ordinal;
        return sort switch
        {
            "priceAsc" => catalog.OrderBy(SortPriceOf).ThenBy(p => p["id"]!.GetValue<string>(), ids),
            "priceDesc" => catalog.OrderByDescending(SortPriceOf).ThenBy(p => p["id"]!.GetValue<string>(), ids),
            "newest" => catalog.OrderByDescending(Created).ThenBy(p => p["id"]!.GetValue<string>(), ids),
            "bestSellers" => catalog
                .OrderByDescending(p => Flag(p, "isBestSeller"))
                .ThenByDescending(p => (decimal)p["rating"]!)
                .ThenBy(p => p["id"]!.GetValue<string>(), ids),
            "featured" => catalog
                .OrderByDescending(p => Flag(p, "isFeatured"))
                .ThenByDescending(p => Flag(p, "isBestSeller"))
                .ThenByDescending(Created)
                .ThenBy(p => p["id"]!.GetValue<string>(), ids),
            _ => throw new ArgumentOutOfRangeException(nameof(sort))
        };
    }

    [Theory]
    [InlineData("featured")]
    [InlineData("priceAsc")]
    [InlineData("priceDesc")]
    [InlineData("newest")]
    [InlineData("bestSellers")]
    public async Task Every_sort_orders_the_whole_catalog_with_an_id_tie_break(string sort)
    {
        await EnsureFixtureAsync();
        var session = NewSession();

        var catalog = await AllProductsAsync(session, List + "sort=newest", 60);
        var expected = IdsOf(Expected(catalog, sort));
        Assert.Equal(22 + 40 + 1 + 2 + 3, expected.Length);

        // The same sequence must come back regardless of how it is sliced into pages.
        foreach (var pageSize in new[] { 60, 24, 7 })
        {
            var actual = IdsOf(await AllProductsAsync(session, List + $"sort={sort}", pageSize));
            Assert.Equal(expected, actual);
        }
    }

    [Theory]
    [InlineData("featured")]
    [InlineData("priceAsc")]
    [InlineData("priceDesc")]
    [InlineData("newest")]
    [InlineData("bestSellers")]
    public async Task Repeating_a_sorted_request_returns_the_identical_page(string sort)
    {
        await EnsureFixtureAsync();
        var session = NewSession();
        var path = List + $"sort={sort}&page=2&pageSize=10";

        var first = IdsOf(await GetJsonOkAsync(session, path));
        var second = IdsOf(await GetJsonOkAsync(session, path));
        var third = IdsOf(await GetJsonOkAsync(NewSession(), path));

        Assert.Equal(10, first.Length);
        Assert.Equal(first, second);
        Assert.Equal(first, third);
    }

    [Fact]
    public async Task Price_ties_are_broken_by_ascending_id_across_a_page_boundary()
    {
        await EnsureFixtureAsync();
        var session = NewSession();

        // srt-000..srt-039 share four prices, so every page boundary lands inside a tie group.
        var all = await AllProductsAsync(session, List + "sort=priceAsc", 3);
        var fixtureRun = all
            .Where(p => p["id"]!.GetValue<string>().StartsWith("srt-0", StringComparison.Ordinal))
            .ToList();

        Assert.Equal(40, fixtureRun.Count);
        Assert.Equal(fixtureRun.OrderBy(SortPriceOf).ThenBy(p => p["id"]!.GetValue<string>(), StringComparer.Ordinal), fixtureRun);
        Assert.Equal(
            Enumerable.Range(0, 10).Select(i => $"srt-{i * 4:D3}"),
            IdsOf(fixtureRun.Where(p => SortPriceOf(p) == 100m)));
    }

    [Fact]
    public async Task Price_sort_uses_the_cheapest_active_variant()
    {
        await EnsureFixtureAsync();
        var session = NewSession();

        var ascending = IdsOf(await AllProductsAsync(session, List + "sort=priceAsc", 60));
        var descending = IdsOf(await AllProductsAsync(session, List + "sort=priceDesc", 60));

        // Active variant costs 125: after the 100/110/120-priced fixture products, before the 130 ones.
        var probe = Array.IndexOf(ascending, "srt-variant-probe");
        var lastBelow = Array.FindLastIndex(ascending, id => id.StartsWith("srt-0", StringComparison.Ordinal) && int.Parse(id[4..]) % 4 <= 2);
        var firstAbove = Array.FindIndex(ascending, id => id.StartsWith("srt-0", StringComparison.Ordinal) && int.Parse(id[4..]) % 4 == 3);
        Assert.InRange(probe, lastBelow + 1, firstAbove - 1);

        // The inactive 10.00 variant and the 50.00 product price must not make it the cheapest.
        Assert.NotEqual("srt-variant-probe", ascending[1]);
        Assert.Equal("srt-cheapest", ascending[0]);
        Assert.Equal("srt-priciest", descending[0]);
    }

    [Fact]
    public async Task Sort_is_applied_before_paging_so_a_late_default_page_item_leads_page_one()
    {
        await EnsureFixtureAsync();
        var session = NewSession();

        // Under the default ordering both extremes are old, unflagged products on a late page ...
        Assert.True(await PageOfAsync(session, List + "sort=featured", "srt-cheapest", 24) >= 2);
        Assert.True(await PageOfAsync(session, List + "sort=featured", "srt-priciest", 24) >= 2);

        // ... but price ordering must surface them on page 1 of the whole catalog.
        var cheapest = IdsOf(await GetJsonOkAsync(session, List + "sort=priceAsc&page=1&pageSize=24"));
        var priciest = IdsOf(await GetJsonOkAsync(session, List + "sort=priceDesc&page=1&pageSize=24"));

        Assert.Equal("srt-cheapest", cheapest[0]);
        Assert.Equal("srt-priciest", priciest[0]);
    }

    [Fact]
    public async Task Omitted_sort_is_the_featured_ordering()
    {
        await EnsureFixtureAsync();
        var session = NewSession();

        var defaulted = IdsOf(await AllProductsAsync(session, List + "x=1", 60));
        var featured = IdsOf(await AllProductsAsync(session, List + "sort=featured", 60));

        Assert.Equal(featured, defaulted);
    }

    [Fact]
    public async Task Unknown_sort_is_rejected()
    {
        var response = await NewSession().Client.GetAsync(List + "sort=alphabetical");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await ApiSession.ReadJsonAsync(response);
        Assert.Equal("InvalidSort", body["errorCode"]!.GetValue<string>());
    }

    [Fact]
    public async Task Home_strips_show_the_top_products_even_when_another_order_buries_them_on_page_three()
    {
        await EnsureFixtureAsync();
        var session = NewSession();

        // Precondition: under price ordering the three strip products sit on the last page (page 3 of 3).
        foreach (var id in new[] { "astrip-featured", "astrip-best", "astrip-new" })
        {
            Assert.Equal(3, await PageOfAsync(session, List + "sort=priceAsc", id, 24));
            Assert.Equal(1, await PageOfAsync(session, List + "sort=priceDesc", id, 24));
        }

        // The three queries the home page issues (HomePage.tsx).
        var featured = await GetJsonOkAsync(session, List + "sort=featured&pageSize=4");
        var bestSellers = await GetJsonOkAsync(session, List + "sort=bestSellers&pageSize=4");
        var newest = await GetJsonOkAsync(session, List + "sort=newest&pageSize=4");

        Assert.Equal("astrip-featured", IdsOf(featured)[0]);
        Assert.Equal(4, IdsOf(featured).Length);
        Assert.All(featured["products"]!.AsArray(), p => Assert.True(p!["isFeatured"]!.GetValue<bool>()));

        // Rating 5.0 is the maximum; the seed already holds two 5.0 best sellers (prod-10, prod-14), so the
        // order among the three is decided by the Id ASC tie-break.
        Assert.Equal(new[] { "astrip-best", "prod-10", "prod-14" }, IdsOf(bestSellers)[..3]);
        Assert.Equal(4, IdsOf(bestSellers).Length);
        Assert.All(bestSellers["products"]!.AsArray(), p => Assert.True(p!["isBestSeller"]!.GetValue<bool>()));

        // newest: strip-new (06-03), strip-featured (06-02), strip-best (06-01), then the newest fixture product.
        Assert.Equal(new[] { "astrip-new", "astrip-featured", "astrip-best" }, IdsOf(newest)[..3]);
        Assert.Equal(4, IdsOf(newest).Length);
    }
}
