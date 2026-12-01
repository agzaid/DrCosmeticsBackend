using LumaBeauty.Domain.Common;

namespace LumaBeauty.Domain.Catalog;

public enum ProductStatus
{
    Published,
    Archived
}

public enum SkinType
{
    All,
    Dry,
    Oily,
    Combination,
    Sensitive
}

public enum MakeupFinish
{
    Matte,
    Dewy,
    Radiant,
    Satin,
    Natural
}

public enum Coverage
{
    Sheer,
    Medium,
    Full
}

public sealed class Product
{
    public string Id { get; set; } = string.Empty;
    public LocalizedText Name { get; set; } = LocalizedText.Empty;
    public string BrandId { get; set; } = string.Empty;
    public string CategoryId { get; set; } = string.Empty;
    public string? SubCategory { get; set; }
    public LocalizedText Description { get; set; } = LocalizedText.Empty;
    public LocalizedText Ingredients { get; set; } = LocalizedText.Empty;
    public LocalizedText HowToUse { get; set; } = LocalizedText.Empty;

    /// <summary>Displayed "from" price. Variant prices are authoritative for purchase.</summary>
    public decimal Price { get; set; }
    public decimal? OriginalPrice { get; set; }
    public decimal Rating { get; set; }
    public int ReviewsCount { get; set; }

    public List<string> SkinTypes { get; set; } = new();
    public MakeupFinish? Finish { get; set; }
    public Coverage? Coverage { get; set; }
    public string? ShadeFamily { get; set; }

    public bool IsFeatured { get; set; }
    public bool IsNewArrival { get; set; }
    public bool IsBestSeller { get; set; }
    public ProductStatus Status { get; set; } = ProductStatus.Published;

    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public byte[] RowVersion { get; set; } = Array.Empty<byte>();

    public List<ProductImage> Images { get; set; } = new();
    public List<ProductVariant> Variants { get; set; } = new();

    public Brand? Brand { get; set; }
    public Category? Category { get; set; }

    public bool IsPublished => Status == ProductStatus.Published;

    public void Archive(DateTime nowUtc)
    {
        Status = ProductStatus.Archived;
        UpdatedAtUtc = nowUtc;
    }

    public bool HasPurchasableVariant() => Variants.Any(v => v.IsActive && v.Stock > 0);
}

public sealed class ProductVariant
{
    public string Id { get; set; } = string.Empty;
    public string ProductId { get; set; } = string.Empty;
    public string Sku { get; set; } = string.Empty;
    public LocalizedText? ShadeName { get; set; }
    public string? ShadeHex { get; set; }
    public string? Size { get; set; }
    public decimal Price { get; set; }
    public int Stock { get; set; }
    public bool IsActive { get; set; } = true;

    /// <summary>Position among the product's variants, as the administrator arranged them (the first is the default).</summary>
    public int SortOrder { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public byte[] RowVersion { get; set; } = Array.Empty<byte>();

    public Product? Product { get; set; }

    public bool IsPurchasable => IsActive && Stock > 0;

    /// <summary>SKUs are machine keys: normalised to upper invariant before persistence.</summary>
    public static string NormalizeSku(string? sku) => (sku ?? string.Empty).Trim().ToUpperInvariant();

    /// <summary>
    /// A SKU for a variant an administrator did not give one. It is still a machine key and still unique, so the
    /// stock, the order lines and the price scraper keep something to hold on to.
    /// </summary>
    public static string NewSku() => $"SKU-{Guid.NewGuid():N}".ToUpperInvariant();
}

public sealed class ProductImage
{
    public int Id { get; set; }
    public string ProductId { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public int SortOrder { get; set; }
    public Product? Product { get; set; }
}

/// <summary>
/// A storefront department. <see cref="Id"/> is a key and nothing else: it is minted once and never means anything.
/// <see cref="Slug"/> is the readable name the storefront puts in its links ("makeup"), and it is what a shopper's
/// filter is matched against.
/// </summary>
public sealed class Category
{
    public string Id { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public LocalizedText Name { get; set; } = LocalizedText.Empty;
    public LocalizedText Description { get; set; } = LocalizedText.Empty;
    public string IconName { get; set; } = string.Empty;
    public string ImageUrl { get; set; } = string.Empty;
    public int SortOrder { get; set; }

    /// <summary>Whether the storefront lists the category. An inactive one is kept (its products stay) but not shown.</summary>
    public bool Active { get; set; } = true;

    public List<Product> Products { get; set; } = new();
}

/// <summary>A make. <see cref="Id"/> is a key; <see cref="Slug"/> is what a storefront link carries.</summary>
public sealed class Brand
{
    public string Id { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Origin { get; set; } = string.Empty;
    public string? LogoUrl { get; set; }

    public List<Product> Products { get; set; } = new();
}
