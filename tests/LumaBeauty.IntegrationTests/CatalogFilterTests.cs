using System.Text.Json.Nodes;
using LumaBeauty.Domain.Catalog;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// A-03 / RF-3 / C-7: every public filter returns its complete match set across pages, including a match that
/// only appears beyond page 1. The oracle is the unfiltered catalog filtered on the client side, so a filter
/// that is ignored, applied after paging, or too loose/strict fails.
/// </summary>
public sealed class CatalogFilterTests : CatalogTestBase
{
    private const string Family = "/api/v1/products?";
    private const string GlowLab = "GlowLab Botanicals";
    private const string Needle = "flt-needle";

    public CatalogFilterTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private static readonly DateTime Oldest = new(2097, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime DecoyTime = new(2097, 3, 1, 0, 0, 0, DateTimeKind.Utc);

    private static ProductSpec FamilyMember(
        string id,
        string nameEn,
        DateTime createdAt,
        decimal price = 175m,
        string categorySlug = "skincare",
        string brandSlug = "glowlab",
        string[]? skin = null,
        MakeupFinish? finish = MakeupFinish.Satin,
        VariantSpec[]? variants = null) => new()
        {
            Id = id,
            NameEn = nameEn,
            NameAr = "سيروم أورورا",
            CategorySlug = categorySlug,
            BrandSlug = brandSlug,
            Price = price,
            SkinTypes = skin ?? new[] { "oily" },
            Finish = finish,
            CreatedAtUtc = createdAt,
            Variants = variants ?? new[] { new VariantSpec($"{id}-v", $"FLT-{id}".ToUpperInvariant(), price, 10) }
        };

    private async Task EnsureFixtureAsync()
    {
        if (await ProductExistsAsync(Needle))
        {
            return;
        }

        var specs = new List<ProductSpec>
        {
            // The match that only appears beyond page 1: the oldest member of a 57-strong family.
            FamilyMember(Needle, "Aurora Needle Serum", Oldest)
        };

        // 56 newer fillers; prices walk 150..199 so both range boundaries are hit exactly.
        for (var i = 0; i < 56; i++)
        {
            specs.Add(FamilyMember(
                $"flt-f-{i:D3}", $"Aurora Serum {i:D3}", Oldest.AddMinutes(i + 1), price: 150m + (i % 50)));
        }

        // Decoys: identical to the family except for exactly one attribute, newest so they would lead page 1.
        specs.Add(FamilyMember("flt-x-category", "Aurora Decoy Category", DecoyTime, categorySlug: "haircare"));
        specs.Add(FamilyMember("flt-x-brand", "Aurora Decoy Brand", DecoyTime, brandSlug: "velvet-rouge"));
        specs.Add(FamilyMember("flt-x-price-low", "Aurora Decoy Low", DecoyTime, price: 149.99m));
        specs.Add(FamilyMember("flt-x-price-high", "Aurora Decoy High", DecoyTime, price: 199.01m));
        specs.Add(FamilyMember("flt-x-skin", "Aurora Decoy Skin", DecoyTime, skin: new[] { "dry" }));
        specs.Add(FamilyMember("flt-x-finish", "Aurora Decoy Finish", DecoyTime, finish: MakeupFinish.Matte));
        specs.Add(FamilyMember("flt-x-search", "Plain Cream", DecoyTime));

        // Stock decoys for C-7.
        specs.Add(FamilyMember(
            "flt-x-stock-zero", "Aurora Decoy Zero Stock", DecoyTime,
            variants: new[] { new VariantSpec("flt-x-stock-zero-v", "FLT-ZERO", 175m, 0) }));
        specs.Add(FamilyMember(
            "flt-x-stock-inactive", "Aurora Decoy Inactive Stock", DecoyTime,
            variants: new[] { new VariantSpec("flt-x-stock-inactive-v", "FLT-INACTIVE", 175m, 10, IsActive: false) }));
        specs.Add(FamilyMember(
            "flt-x-stock-mixed", "Aurora Decoy Mixed Stock", DecoyTime,
            variants: new[]
            {
                new VariantSpec("flt-x-stock-mixed-a", "FLT-MIXED-A", 175m, 0),
                new VariantSpec("flt-x-stock-mixed-b", "FLT-MIXED-B", 175m, 3)
            }));

        // Luma Signature product outside makeup, so brand-only and category+brand differ.
        specs.Add(FamilyMember(
            "flt-ls-skin", "Signature Skin Care", DecoyTime, categorySlug: "skincare", brandSlug: "luma-signature"));

        await AddProductsAsync(specs);
    }

    private static string Q(string name, string value) => $"{name}={Uri.EscapeDataString(value)}";

    private static bool Contains(JsonNode? text, string needle) =>
        text is not null && text.GetValue<string>().Contains(needle, StringComparison.OrdinalIgnoreCase);

    private async Task AssertFilterAsync(
        string filterQuery,
        Func<JsonNode, bool> matches,
        string[] mustBeExcluded,
        bool needleMustMatch = true)
    {
        await EnsureFixtureAsync();
        var session = NewSession();

        var full = await AllProductsAsync(session, Family + "sort=newest", 60);
        var fullIds = IdsOf(full);
        foreach (var excluded in mustBeExcluded)
        {
            Assert.Contains(excluded, fullIds);
        }

        var expected = full.Where(matches).Select(p => p["id"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        Assert.True(expected.Count > 24, $"fixture must give '{filterQuery}' more than one page, got {expected.Count}");
        Assert.Equal(needleMustMatch, expected.Contains(Needle));

        var path = Family + filterQuery;
        var actual = await AllProductsAsync(session, path, 24);
        var actualIds = IdsOf(actual);

        Assert.Equal(actualIds.Length, actualIds.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(expected.OrderBy(id => id, StringComparer.Ordinal), actualIds.OrderBy(id => id, StringComparer.Ordinal));

        var firstPage = await GetJsonOkAsync(session, $"{path}&page=1&pageSize=24");
        Assert.Equal(expected.Count, firstPage["total"]!.GetValue<int>());
        Assert.Equal((int)Math.Ceiling(expected.Count / 24d), firstPage["totalPages"]!.GetValue<int>());

        foreach (var excluded in mustBeExcluded)
        {
            Assert.DoesNotContain(excluded, actualIds);
        }

        if (needleMustMatch)
        {
            Assert.True(
                await PageOfAsync(session, path, Needle, 24) > 1,
                "the needle must only be reachable beyond page 1 for this filter");
        }
    }

    [Fact]
    public Task Category_filter_returns_every_page_of_matches() =>
        AssertFilterAsync(
            "category=skincare",
            p => p["category"]!.GetValue<string>() == "skincare",
            new[] { "flt-x-category" });

    [Fact]
    public Task Price_range_is_inclusive_and_covers_all_pages() =>
        AssertFilterAsync(
            "minPrice=150&maxPrice=199",
            p => (decimal)p["price"]! is >= 150m and <= 199m,
            new[] { "flt-x-price-low", "flt-x-price-high" });

    [Fact]
    public Task In_stock_filter_covers_all_pages_and_requires_an_active_stocked_variant() =>
        AssertFilterAsync(
            "inStock=true",
            HasPurchasableVariant,
            new[] { "flt-x-stock-zero", "flt-x-stock-inactive" });

    [Fact]
    public Task Skin_type_filter_covers_all_pages() =>
        AssertFilterAsync(
            "skinType=oily",
            p => p["skinType"]!.AsArray().Any(value => value!.GetValue<string>() == "oily"),
            new[] { "flt-x-skin" });

    [Fact]
    public Task Finish_filter_covers_all_pages() =>
        AssertFilterAsync(
            "finish=satin",
            p => p["finish"]?.GetValue<string>() == "satin",
            new[] { "flt-x-finish" });

    [Fact]
    public Task Search_filter_covers_all_pages() =>
        AssertFilterAsync(
            "search=Aurora",
            p => Contains(p["name"]!["en"], "Aurora") || Contains(p["name"]!["ar"], "Aurora")
                || Contains(p["description"]!["en"], "Aurora") || Contains(p["description"]!["ar"], "Aurora")
                || Contains(p["brand"], "Aurora") || Contains(p["subCategory"], "Aurora"),
            new[] { "flt-x-search" });

    [Fact]
    public Task Brand_filter_matches_the_slug_across_all_pages() =>
        AssertFilterAsync(
            "brand=glowlab",
            p => p["brand"]!.GetValue<string>() == GlowLab,
            new[] { "flt-x-brand" });

    /// <summary>
    /// ?brand= carries the slug and nothing else. The display name the slug was made from is not an identifier any
    /// more, so it selects no product rather than the brand's catalogue.
    /// </summary>
    [Fact]
    public async Task A_brand_display_name_no_longer_filters()
    {
        await EnsureFixtureAsync();

        var body = await GetJsonOkAsync(NewSession(), Family + Q("brand", GlowLab));

        Assert.Equal(0, body["total"]!.GetValue<int>());
        Assert.Equal(0, body["totalPages"]!.GetValue<int>());
        Assert.Empty(IdsOf(body));
    }

    [Fact]
    public async Task Luma_signature_brand_matches_by_slug()
    {
        await EnsureFixtureAsync();
        var session = NewSession();

        var full = await AllProductsAsync(session, Family + "sort=newest", 60);
        var expected = IdsOf(full.Where(p => p["brand"]!.GetValue<string>() == "Luma Signature"));
        Assert.Contains("flt-ls-skin", expected);
        Assert.True(expected.Length > 2);

        var actual = IdsOf(await AllProductsAsync(session, Family + "brand=luma-signature", 24));

        Assert.Equal(expected.OrderBy(id => id, StringComparer.Ordinal), actual.OrderBy(id => id, StringComparer.Ordinal));
        Assert.DoesNotContain(Needle, actual);
    }

    [Fact]
    public async Task Category_and_brand_filters_compose_as_an_intersection()
    {
        await EnsureFixtureAsync();
        var session = NewSession();

        var full = await AllProductsAsync(session, Family + "sort=newest", 60);
        var makeup = full.Where(p => p["category"]!.GetValue<string>() == "makeup").ToList();
        var signature = full.Where(p => p["brand"]!.GetValue<string>() == "Luma Signature").ToList();
        var expected = IdsOf(makeup.Where(p => p["brand"]!.GetValue<string>() == "Luma Signature"));

        // The fixture only proves composition when each single filter yields strictly more than the pair.
        Assert.True(makeup.Count > expected.Length);
        Assert.True(signature.Count > expected.Length);
        Assert.NotEmpty(expected);

        var actual = IdsOf(await AllProductsAsync(session, Family + "category=makeup&brand=luma-signature", 24));

        Assert.Equal(expected.OrderBy(id => id, StringComparer.Ordinal), actual.OrderBy(id => id, StringComparer.Ordinal));
        Assert.DoesNotContain("flt-ls-skin", actual);

        var reverse = IdsOf(await AllProductsAsync(session, Family + "brand=luma-signature&category=skincare", 24));
        Assert.Equal(new[] { "flt-ls-skin" }, reverse);
    }

    [Fact]
    public async Task Unknown_brand_matches_nothing()
    {
        await EnsureFixtureAsync();

        var body = await GetJsonOkAsync(NewSession(), Family + "brand=no-such-brand");

        Assert.Equal(0, body["total"]!.GetValue<int>());
        Assert.Equal(0, body["totalPages"]!.GetValue<int>());
        Assert.Empty(IdsOf(body));
    }

    [Fact]
    public async Task Zero_stock_variant_is_still_listed_but_excluded_by_in_stock()
    {
        await EnsureFixtureAsync();
        var session = NewSession();

        var listed = await GetJsonOkAsync(session, Family + "ids=flt-x-stock-zero,flt-x-stock-mixed,flt-x-stock-inactive");
        Assert.Equal(3, listed["total"]!.GetValue<int>());
        var zero = listed["products"]!.AsArray().Single(p => p!["id"]!.GetValue<string>() == "flt-x-stock-zero")!;
        Assert.Equal(0, zero["variants"]![0]!["stock"]!.GetValue<int>());

        var inStock = await GetJsonOkAsync(session, Family + "inStock=true&ids=flt-x-stock-zero,flt-x-stock-mixed,flt-x-stock-inactive");

        // Only the product that has an active variant with stock survives; the zero-stock and the
        // inactive-but-stocked products are excluded.
        Assert.Equal(new[] { "flt-x-stock-mixed" }, IdsOf(inStock));
        Assert.Equal(1, inStock["total"]!.GetValue<int>());

        var explicitFalse = await GetJsonOkAsync(session, Family + "inStock=false&ids=flt-x-stock-zero,flt-x-stock-mixed,flt-x-stock-inactive");
        Assert.Equal(3, explicitFalse["total"]!.GetValue<int>());
    }

    [Fact]
    public async Task Filters_combine_with_each_other_across_pages()
    {
        await EnsureFixtureAsync();
        var session = NewSession();

        // category + brand + price + skin + finish + inStock + search all at once: exactly the family minus every decoy.
        var query = "category=skincare&brand=glowlab&minPrice=150&maxPrice=199&skinType=oily&finish=satin&inStock=true&search=Aurora";

        var full = await AllProductsAsync(session, Family + "sort=newest", 60);
        var expected = IdsOf(full.Where(p =>
            p["category"]!.GetValue<string>() == "skincare"
            && p["brand"]!.GetValue<string>() == GlowLab
            && (decimal)p["price"]! is >= 150m and <= 199m
            && p["skinType"]!.AsArray().Any(v => v!.GetValue<string>() == "oily")
            && p["finish"]?.GetValue<string>() == "satin"
            && HasPurchasableVariant(p)
            && Contains(p["name"]!["en"], "Aurora")));

        var actual = IdsOf(await AllProductsAsync(session, Family + query, 24));

        Assert.Equal(57 + 1, actual.Length); // needle + 56 fillers + stock-mixed
        Assert.Equal(expected.OrderBy(id => id, StringComparer.Ordinal), actual.OrderBy(id => id, StringComparer.Ordinal));
        Assert.Contains(Needle, actual);
        Assert.Contains("flt-x-stock-mixed", actual);
    }
}
