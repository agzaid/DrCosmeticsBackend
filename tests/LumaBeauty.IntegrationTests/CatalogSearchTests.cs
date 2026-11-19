using System.Text.Json.Nodes;
using LumaBeauty.Domain.Catalog;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// A-06: search matches name.en, name.ar, description.en, description.ar, brand name and subCategory, is
/// case-insensitive, and treats <c>%</c>, <c>_</c> and <c>[</c> in the term as literal characters.
/// </summary>
public sealed class CatalogSearchTests : CatalogTestBase
{
    private const string List = "/api/v1/products?";

    public CatalogSearchTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private async Task EnsureFixtureAsync()
    {
        if (await ProductExistsAsync("srch-name-en"))
        {
            return;
        }

        using (var scope = Fixture.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Brands.Add(new Brand
            {
                Id = $"brand-{Guid.NewGuid():N}",
                Slug = "zephyrine-atelier",
                Name = "Zephyrine Atelier",
                Origin = "France"
            });
            await db.SaveChangesAsync();
        }

        await AddProductsAsync(new[]
        {
            new ProductSpec { Id = "srch-name-en", NameEn = "Quokka Radiance Cream" },
            new ProductSpec { Id = "srch-name-ar", NameAr = "كريم الكاكايا الملكي" },
            new ProductSpec { Id = "srch-desc-en", DescriptionEn = "Infused with Marzipan extract" },
            new ProductSpec { Id = "srch-desc-ar", DescriptionAr = "بخلاصة الزعفران الفاخر" },
            new ProductSpec { Id = "srch-brand-1", BrandSlug = "zephyrine-atelier" },
            new ProductSpec { Id = "srch-brand-2", BrandSlug = "zephyrine-atelier", CategorySlug = "tools" },
            new ProductSpec { Id = "srch-subcat", SubCategory = "Nailology" },

            // Wildcard probes: each literal product has a look-alike that would match if the character were a wildcard.
            new ProductSpec { Id = "srch-pct-literal", NameEn = "Pure 50% Aloe" },
            new ProductSpec { Id = "srch-pct-decoy", NameEn = "Pure 50 Aloe Gel" },
            new ProductSpec { Id = "srch-und-literal", NameEn = "Glow_Serum Plus" },
            new ProductSpec { Id = "srch-und-decoy", NameEn = "GlowXSerum Plus" },
            new ProductSpec { Id = "srch-brk-literal", NameEn = "Limited [Gold] Edition" },
            new ProductSpec { Id = "srch-brk-decoy", NameEn = "Limited Gold Edition" }
        });
    }

    private static bool Has(JsonNode? text, string term) =>
        text is not null && text.GetValue<string>().Contains(term, StringComparison.OrdinalIgnoreCase);

    private static bool MatchesAnyField(JsonNode product, string term) =>
        Has(product["name"]!["en"], term) || Has(product["name"]!["ar"], term)
        || Has(product["description"]!["en"], term) || Has(product["description"]!["ar"], term)
        || Has(product["brand"], term) || Has(product["subCategory"], term);

    /// <summary>The API result for a term equals "every catalog product with the term in a searchable field".</summary>
    private async Task<string[]> SearchAsync(string term, params string[] mustMatch)
    {
        await EnsureFixtureAsync();
        var session = NewSession();

        var catalog = await AllProductsAsync(session, List + "sort=newest", 60);
        var expected = IdsOf(catalog.Where(p => MatchesAnyField(p, term.Trim())))
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();

        var actual = IdsOf(await AllProductsAsync(session, List + "search=" + Uri.EscapeDataString(term), 60))
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(expected, actual);
        foreach (var id in mustMatch)
        {
            Assert.Contains(id, actual);
        }

        return actual;
    }

    [Fact]
    public async Task Search_matches_the_english_name()
    {
        var ids = await SearchAsync("Quokka", "srch-name-en");

        Assert.Equal(new[] { "srch-name-en" }, ids);
    }

    [Fact]
    public async Task Search_matches_the_arabic_name()
    {
        var ids = await SearchAsync("كاكايا", "srch-name-ar");

        Assert.Equal(new[] { "srch-name-ar" }, ids);
    }

    [Fact]
    public async Task Search_matches_the_english_description()
    {
        var ids = await SearchAsync("Marzipan", "srch-desc-en");

        Assert.Equal(new[] { "srch-desc-en" }, ids);
    }

    [Fact]
    public async Task Search_matches_the_arabic_description()
    {
        var ids = await SearchAsync("الزعفران", "srch-desc-ar");

        Assert.Equal(new[] { "srch-desc-ar" }, ids);
    }

    [Fact]
    public async Task Search_matches_the_brand_name()
    {
        var ids = await SearchAsync("Zephyrine", "srch-brand-1", "srch-brand-2");

        Assert.Equal(new[] { "srch-brand-1", "srch-brand-2" }, ids);
    }

    [Fact]
    public async Task Search_matches_the_sub_category()
    {
        var ids = await SearchAsync("Nailology", "srch-subcat");

        Assert.Equal(new[] { "srch-subcat" }, ids);
    }

    [Theory]
    [InlineData("quokka")]
    [InlineData("QUOKKA")]
    [InlineData("qUoKkA rAdIaNcE")]
    [InlineData("  Quokka  ")]
    [InlineData("okka rad")]
    public async Task Search_is_case_insensitive_trimmed_and_matches_inside_words(string term)
    {
        var ids = await SearchAsync(term, "srch-name-en");

        Assert.Equal(new[] { "srch-name-en" }, ids);
    }

    [Fact]
    public async Task Search_is_case_insensitive_for_brand_and_sub_category()
    {
        Assert.Equal(new[] { "srch-brand-1", "srch-brand-2" }, await SearchAsync("zEpHyRiNe aTeLiEr"));
        Assert.Equal(new[] { "srch-subcat" }, await SearchAsync("NAILOLOGY"));
    }

    [Fact]
    public async Task Percent_in_the_term_is_a_literal_character()
    {
        // "50% Aloe" would also match "Pure 50 Aloe Gel" if % were a LIKE wildcard.
        var ids = await SearchAsync("50% Aloe", "srch-pct-literal");

        Assert.Equal(new[] { "srch-pct-literal" }, ids);
    }

    [Fact]
    public async Task A_lone_percent_matches_only_products_that_contain_a_percent_sign()
    {
        var ids = await SearchAsync("%", "srch-pct-literal");

        Assert.DoesNotContain("srch-pct-decoy", ids);
        Assert.True(ids.Length < 20, "a wildcard '%' would have matched the whole catalog");
    }

    [Fact]
    public async Task Underscore_in_the_term_is_a_literal_character()
    {
        // "Glow_Serum" would also match "GlowXSerum Plus" if _ were a single-character wildcard.
        var ids = await SearchAsync("Glow_Serum", "srch-und-literal");

        Assert.Equal(new[] { "srch-und-literal" }, ids);
    }

    [Fact]
    public async Task A_lone_underscore_matches_only_products_that_contain_an_underscore()
    {
        var ids = await SearchAsync("_", "srch-und-literal");

        Assert.DoesNotContain("srch-und-decoy", ids);
        Assert.True(ids.Length < 20, "a wildcard '_' would have matched the whole catalog");
    }

    [Fact]
    public async Task Opening_bracket_in_the_term_is_a_literal_character()
    {
        // "[Gold]" as a LIKE character class would match any product containing g, o, l or d.
        var ids = await SearchAsync("[Gold]", "srch-brk-literal");

        Assert.Equal(new[] { "srch-brk-literal" }, ids);
    }

    [Fact]
    public async Task Search_without_a_match_returns_an_empty_page()
    {
        await EnsureFixtureAsync();

        var body = await GetJsonOkAsync(NewSession(), List + "search=zzz-no-such-product-zzz");

        Assert.Equal(0, body["total"]!.GetValue<int>());
        Assert.Equal(0, body["totalPages"]!.GetValue<int>());
        Assert.Empty(IdsOf(body));
    }

    [Fact]
    public async Task Search_composes_with_filters()
    {
        await EnsureFixtureAsync();
        var session = NewSession();

        var both = IdsOf(await GetJsonOkAsync(session, List + "search=Zephyrine"));
        var toolsOnly = IdsOf(await GetJsonOkAsync(session, List + "search=Zephyrine&category=tools"));

        Assert.Equal(new[] { "srch-brand-1", "srch-brand-2" }, both.OrderBy(id => id, StringComparer.Ordinal));
        Assert.Equal(new[] { "srch-brand-2" }, toolsOnly);
    }
}
