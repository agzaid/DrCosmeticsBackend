using LumaBeauty.Application.Common;

namespace LumaBeauty.Application.Administration;

public sealed record VariantWriteDto(
    string? Id,
    string? Sku,
    LocalizedDto? ShadeName,
    string? ShadeHex,
    string? Size,
    decimal Price,
    int Stock,
    bool IsActive = true);

/// <summary>
/// A product as an administrator saves it. The brand and the category are named by their keys, never by a name or a
/// slug: renaming a brand must not move the products that carry it.
/// </summary>
public sealed record ProductWriteDto(
    LocalizedDto? Name,
    string? BrandId,
    string? CategoryId,
    string? SubCategory,
    LocalizedDto? Description,
    LocalizedDto? Ingredients,
    LocalizedDto? HowToUse,
    decimal Price,
    decimal? OriginalPrice,
    decimal Rating,
    int ReviewsCount,
    List<string>? Images,
    List<string>? SkinType,
    string? Finish,
    string? Coverage,
    string? ShadeFamily,
    bool IsFeatured,
    bool IsNewArrival,
    bool IsBestSeller,
    string? Status,
    List<VariantWriteDto>? Variants);

public sealed record InventoryAdjustRequest(
    string? ProductId,
    string? VariantId,
    int? Delta,
    int? NewStock,
    string? ExpectedVersion,
    string? Reason);

public sealed record DiscountWriteDto(
    string? Code,
    string? Type,
    decimal Value,
    decimal MinOrderAmount,
    decimal? MaxDiscount,
    DateTime ExpiryDate,
    int UsageLimit,
    bool Active = true);
