using System.Net;
using System.Text.Json.Nodes;
using LumaBeauty.Domain.Catalog;
using LumaBeauty.Domain.Common;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LumaBeauty.IntegrationTests;

/// <summary>Shared fixture builders and readers for the catalog test classes (one database per class).</summary>
public abstract class CatalogTestBase : ApiTestBase
{
    protected CatalogTestBase(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    protected sealed record VariantSpec(
        string Id,
        string Sku,
        decimal Price,
        int Stock,
        bool IsActive = true,
        string? ShadeEn = null,
        string? ShadeAr = null,
        string? Size = null);

    protected sealed class ProductSpec
    {
        public required string Id { get; init; }
        public string NameEn { get; init; } = "Catalog fixture product";
        public string NameAr { get; init; } = "منتج اختباري";
        public string DescriptionEn { get; init; } = "Fixture description";
        public string DescriptionAr { get; init; } = "وصف اختباري";

        /// <summary>The brand's slug; <see cref="AddProductsAsync"/> turns it into the key the product row holds.</summary>
        public string BrandSlug { get; init; } = "luma-signature";

        /// <summary>The category's slug, resolved to its key the same way.</summary>
        public string CategorySlug { get; init; } = "makeup";

        public string? SubCategory { get; init; }
        public decimal Price { get; init; } = 100m;
        public decimal Rating { get; init; } = 4m;
        public bool IsFeatured { get; init; }
        public bool IsNewArrival { get; init; }
        public bool IsBestSeller { get; init; }
        public ProductStatus Status { get; init; } = ProductStatus.Published;
        public string[] SkinTypes { get; init; } = Array.Empty<string>();
        public MakeupFinish? Finish { get; init; }
        public DateTime CreatedAtUtc { get; init; } = new(2097, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        public VariantSpec[]? Variants { get; init; }
    }

    /// <summary>Inserts fixture products straight through EF (bypassing the admin API) in one batch.</summary>
    protected async Task AddProductsAsync(IEnumerable<ProductSpec> specs)
    {
        using var scope = Fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        // A product is stored against minted keys, so the readable slugs a spec carries are resolved first.
        var brandKeys = await db.Brands.ToDictionaryAsync(brand => brand.Slug, brand => brand.Id);
        var categoryKeys = await db.Categories.ToDictionaryAsync(category => category.Slug, category => category.Id);

        foreach (var spec in specs)
        {
            var product = new Product
            {
                Id = spec.Id,
                Name = LocalizedText.Create(spec.NameEn, spec.NameAr),
                BrandId = brandKeys[spec.BrandSlug],
                CategoryId = categoryKeys[spec.CategorySlug],
                SubCategory = spec.SubCategory,
                Description = LocalizedText.Create(spec.DescriptionEn, spec.DescriptionAr),
                Ingredients = LocalizedText.Create("Test", "اختبار"),
                HowToUse = LocalizedText.Create("Test", "اختبار"),
                Price = spec.Price,
                Rating = spec.Rating,
                ReviewsCount = 0,
                SkinTypes = spec.SkinTypes.ToList(),
                Finish = spec.Finish,
                IsFeatured = spec.IsFeatured,
                IsNewArrival = spec.IsNewArrival,
                IsBestSeller = spec.IsBestSeller,
                Status = spec.Status,
                CreatedAtUtc = spec.CreatedAtUtc,
                UpdatedAtUtc = spec.CreatedAtUtc
            };

            var variants = spec.Variants
                ?? new[] { new VariantSpec($"{spec.Id}-v1", $"SKU-{spec.Id}".ToUpperInvariant(), spec.Price, 10) };

            foreach (var variant in variants)
            {
                product.Variants.Add(new ProductVariant
                {
                    Id = variant.Id,
                    ProductId = spec.Id,
                    Sku = variant.Sku,
                    ShadeName = variant.ShadeEn is null && variant.ShadeAr is null
                        ? null
                        : LocalizedText.Create(variant.ShadeEn, variant.ShadeAr),
                    Size = variant.Size,
                    Price = variant.Price,
                    Stock = variant.Stock,
                    IsActive = variant.IsActive,
                    CreatedAtUtc = spec.CreatedAtUtc,
                    UpdatedAtUtc = spec.CreatedAtUtc
                });
            }

            db.Products.Add(product);
        }

        await db.SaveChangesAsync();
    }

    protected async Task<bool> ProductExistsAsync(string productId)
    {
        using var scope = Fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.Products.AnyAsync(product => product.Id == productId);
    }

    protected static async Task<JsonNode> GetJsonOkAsync(ApiSession session, string path)
    {
        var response = await session.Client.GetAsync(path);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {path} -> {(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    protected static string[] IdsOf(JsonNode listBody) =>
        listBody["products"]!.AsArray().Select(product => product!["id"]!.GetValue<string>()).ToArray();

    /// <summary>Walks every page of <paramref name="path"/> (which must already contain '?') and returns the products in page order.</summary>
    protected static async Task<List<JsonNode>> AllProductsAsync(ApiSession session, string path, int pageSize)
    {
        var products = new List<JsonNode>();
        for (var page = 1; ; page++)
        {
            var body = await GetJsonOkAsync(session, $"{path}&page={page}&pageSize={pageSize}");
            products.AddRange(body["products"]!.AsArray().Select(product => product!));

            if (page >= body["totalPages"]!.GetValue<int>())
            {
                return products;
            }
        }
    }

    protected static string[] IdsOf(IEnumerable<JsonNode> products) =>
        products.Select(product => product["id"]!.GetValue<string>()).ToArray();

    /// <summary>The 1-based page on which <paramref name="productId"/> appears for the query, or 0 when it never appears.</summary>
    protected static async Task<int> PageOfAsync(ApiSession session, string path, string productId, int pageSize)
    {
        for (var page = 1; ; page++)
        {
            var body = await GetJsonOkAsync(session, $"{path}&page={page}&pageSize={pageSize}");
            if (IdsOf(body).Contains(productId, StringComparer.Ordinal))
            {
                return page;
            }

            if (page >= body["totalPages"]!.GetValue<int>())
            {
                return 0;
            }
        }
    }

    /// <summary>Cheapest active variant price, falling back to the product price (the documented price sort key).</summary>
    protected static decimal SortPriceOf(JsonNode product)
    {
        var active = product["variants"]!.AsArray()
            .Where(variant => variant!["isActive"]!.GetValue<bool>())
            .Select(variant => (decimal)variant!["price"]!)
            .ToList();

        return active.Count > 0 ? active.Min() : (decimal)product["price"]!;
    }

    protected static bool HasPurchasableVariant(JsonNode product) =>
        product["variants"]!.AsArray().Any(variant =>
            variant!["isActive"]!.GetValue<bool>() && variant["stock"]!.GetValue<int>() > 0);

    /// <summary>A complete admin create/update payload; <paramref name="overrides"/> replaces top-level fields.</summary>
    protected async Task<Dictionary<string, object?>> AdminProductPayloadAsync(
        string nameEn,
        string nameAr,
        object[] variants,
        IDictionary<string, object?>? overrides = null)
    {
        var payload = new Dictionary<string, object?>
        {
            ["name"] = new { en = nameEn, ar = nameAr },
            ["brandId"] = await BrandKeyAsync("Luma Signature"),
            ["categoryId"] = await CategoryKeyAsync("makeup"),
            ["subCategory"] = "Fixture",
            ["description"] = new { en = "Fixture description", ar = "وصف اختباري" },
            ["ingredients"] = new { en = "Test", ar = "اختبار" },
            ["howToUse"] = new { en = "Test", ar = "اختبار" },
            ["price"] = 300m,
            ["originalPrice"] = null,
            ["rating"] = 0m,
            ["reviewsCount"] = 0,
            ["images"] = new[] { "https://example.com/fixture.jpg" },
            ["skinType"] = new[] { "all" },
            ["finish"] = null,
            ["coverage"] = null,
            ["shadeFamily"] = null,
            ["isFeatured"] = false,
            ["isNewArrival"] = false,
            ["isBestSeller"] = false,
            ["status"] = "published",
            ["variants"] = variants
        };

        if (overrides is not null)
        {
            foreach (var (key, value) in overrides)
            {
                payload[key] = value;
            }
        }

        return payload;
    }

    protected static object VariantPayload(
        string sku,
        decimal price = 300m,
        int stock = 5,
        bool isActive = true,
        string? shadeEn = null,
        string? shadeAr = null,
        string? id = null) => new
        {
            id,
            sku,
            shadeName = shadeEn is null && shadeAr is null ? null : new { en = shadeEn ?? string.Empty, ar = shadeAr ?? string.Empty },
            shadeHex = (string?)null,
            size = "8g",
            price,
            stock,
            isActive
        };

    protected async Task<(ApiSession Admin, JsonNode Product)> CreateProductViaAdminAsync(
        ApiSession? admin,
        string nameEn,
        string nameAr,
        object[] variants,
        IDictionary<string, object?>? overrides = null)
    {
        admin ??= (await NewLoggedInSessionAsync(admin: true)).Session;
        await admin.RefreshCsrfAsync();

        var response = await admin.SendAsync(
            HttpMethod.Post, "/api/v1/admin/products", await AdminProductPayloadAsync(nameEn, nameAr, variants, overrides));
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"admin create -> {(int)response.StatusCode}: {text}");

        return (admin, JsonNode.Parse(text)!["product"]!);
    }
}
