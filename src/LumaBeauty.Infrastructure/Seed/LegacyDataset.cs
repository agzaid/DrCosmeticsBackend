using System.Text.Json;

namespace LumaBeauty.Infrastructure.Seed;

/// <summary>
/// The prototype's operational data (<c>data/db.json</c>) as plain, untransformed JSON-shaped values. Dates stay
/// strings and optional values stay null so every consumer (the importer and the independent reconciliation)
/// applies the documented normalisation itself. Users and idempotency keys are parsed but never imported.
/// </summary>
public sealed class LegacyDataset
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public List<LegacyCategory> Categories { get; set; } = new();
    public List<LegacyBrand> Brands { get; set; } = new();
    public List<LegacyBanner> Banners { get; set; } = new();
    public List<LegacyDiscountCode> DiscountCodes { get; set; } = new();
    public List<LegacyProduct> Products { get; set; } = new();
    public List<LegacyOrder> Orders { get; set; } = new();
    public List<LegacyUser> Users { get; set; } = new();
    public Dictionary<string, LegacyIdempotencyRecord> IdempotencyKeys { get; set; } = new();

    public static async Task<LegacyDataset> ReadAsync(Stream utf8Json, CancellationToken cancellationToken = default)
    {
        var dataset = await JsonSerializer.DeserializeAsync<LegacyDataset>(utf8Json, JsonOptions, cancellationToken);
        return dataset ?? throw new InvalidDataException("The legacy data document is empty.");
    }

    public static async Task<LegacyDataset> ReadFileAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = File.OpenRead(path);
        return await ReadAsync(stream, cancellationToken);
    }
}

public sealed class LegacyLocalized
{
    public string En { get; set; } = string.Empty;
    public string Ar { get; set; } = string.Empty;
}

public sealed class LegacyCategory
{
    public string Id { get; set; } = string.Empty;
    public LegacyLocalized Name { get; set; } = new();
    public LegacyLocalized Description { get; set; } = new();
    public string? IconName { get; set; }
    public string? ImageUrl { get; set; }
}

public sealed class LegacyBrand
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Origin { get; set; }
    public string? LogoUrl { get; set; }
}

public sealed class LegacyBanner
{
    public string Id { get; set; } = string.Empty;
    public LegacyLocalized Title { get; set; } = new();
    public LegacyLocalized Subtitle { get; set; } = new();
    public LegacyLocalized Badge { get; set; } = new();
    public LegacyLocalized CtaText { get; set; } = new();
    public string? CtaCategory { get; set; }
    public string? ImageUrl { get; set; }
    public string? DiscountCode { get; set; }
    public bool Active { get; set; }
    public int Order { get; set; }
}

public sealed class LegacyDiscountCode
{
    public string Code { get; set; } = string.Empty;
    public string Type { get; set; } = "percentage";
    public decimal Value { get; set; }
    public decimal MinOrderAmount { get; set; }
    public decimal? MaxDiscount { get; set; }
    public string? ExpiryDate { get; set; }
    public int UsageLimit { get; set; }
    public int CurrentUsage { get; set; }
    public bool Active { get; set; } = true;
}

public sealed class LegacyProduct
{
    public string Id { get; set; } = string.Empty;
    public LegacyLocalized Name { get; set; } = new();
    public string Brand { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string? SubCategory { get; set; }
    public LegacyLocalized Description { get; set; } = new();
    public LegacyLocalized Ingredients { get; set; } = new();
    public LegacyLocalized HowToUse { get; set; } = new();
    public decimal Price { get; set; }
    public decimal? OriginalPrice { get; set; }
    public decimal Rating { get; set; }
    public int ReviewsCount { get; set; }
    public List<string> Images { get; set; } = new();
    public List<LegacyVariant> Variants { get; set; } = new();
    public List<string>? SkinType { get; set; }
    public string? Finish { get; set; }
    public string? Coverage { get; set; }
    public string? ShadeFamily { get; set; }
    public bool? IsFeatured { get; set; }
    public bool? IsNewArrival { get; set; }
    public bool? IsBestSeller { get; set; }
    public string? Status { get; set; }
    public string? CreatedAt { get; set; }
}

public sealed class LegacyVariant
{
    public string Id { get; set; } = string.Empty;
    public string Sku { get; set; } = string.Empty;
    public LegacyLocalized? ShadeName { get; set; }
    public string? ShadeHex { get; set; }
    public string? Size { get; set; }
    public decimal Price { get; set; }
    public int Stock { get; set; }
}

public sealed class LegacyOrder
{
    public string Id { get; set; } = string.Empty;
    public string OrderNumber { get; set; } = string.Empty;
    public string? CustomerId { get; set; }
    public string? CustomerEmail { get; set; }
    public LegacyAddress ShippingAddress { get; set; } = new();
    public List<LegacyOrderItem> Items { get; set; } = new();
    public decimal Subtotal { get; set; }
    public decimal DiscountAmount { get; set; }
    public string? DiscountCode { get; set; }
    public decimal DeliveryFee { get; set; }
    public decimal Total { get; set; }
    public string? PaymentMethod { get; set; }
    public string Status { get; set; } = "Pending";
    public List<LegacyStatusHistory> StatusHistory { get; set; } = new();
    public bool? StockRestored { get; set; }
    public string? CreatedAt { get; set; }
    public string? UpdatedAt { get; set; }
}

public sealed class LegacyAddress
{
    public string FullName { get; set; } = string.Empty;
    public string MobileNumber { get; set; } = string.Empty;
    public string Governorate { get; set; } = string.Empty;
    public string City { get; set; } = string.Empty;
    public string StreetAddress { get; set; } = string.Empty;
    public string? BuildingApt { get; set; }
    public string? DeliveryNotes { get; set; }
}

public sealed class LegacyOrderItem
{
    public string? Id { get; set; }
    public string ProductId { get; set; } = string.Empty;
    public LegacyLocalized ProductName { get; set; } = new();
    public string Brand { get; set; } = string.Empty;
    public string VariantId { get; set; } = string.Empty;
    public string VariantSku { get; set; } = string.Empty;
    public LegacyLocalized? ShadeName { get; set; }
    public string? ShadeHex { get; set; }
    public string? Size { get; set; }
    public decimal UnitPrice { get; set; }
    public int Quantity { get; set; }
    public string? Image { get; set; }
    public int Stock { get; set; }
}

public sealed class LegacyStatusHistory
{
    public string Status { get; set; } = string.Empty;
    public string ChangedAt { get; set; } = string.Empty;
    public string? Note { get; set; }
}

/// <summary>Parsed so it can be accounted for; profiles are never imported (identity accounts are created by admin setup).</summary>
public sealed class LegacyUser
{
    public string Id { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string? FullName { get; set; }
    public string? MobileNumber { get; set; }
    public string? Role { get; set; }
}

public sealed class LegacyIdempotencyRecord
{
    public string? OrderId { get; set; }
    public string? CreatedAt { get; set; }
}
