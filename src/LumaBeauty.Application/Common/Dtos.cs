using LumaBeauty.Application.UseCases.Orders.Queries.GetAdminOrders;

namespace LumaBeauty.Application.Common;

public sealed record LocalizedDto(string En, string Ar)
{
    public static LocalizedDto Empty { get; } = new(string.Empty, string.Empty);
}

/// <param name="Version">
/// Opaque optimistic-concurrency token (base64 row version). Only admin reads populate it; it is what
/// <c>POST /admin/inventory/adjust</c> expects as <c>expectedVersion</c> for an absolute stock set.
/// </param>
public sealed record VariantDto(
    string Id,
    string Sku,
    LocalizedDto? ShadeName,
    string? ShadeHex,
    string? Size,
    decimal Price,
    int Stock,
    bool IsActive,
    string? Version = null);

public sealed class ProductDto
{
    public string Id { get; init; } = string.Empty;
    public LocalizedDto Name { get; init; } = LocalizedDto.Empty;

    /// <summary>The brand's key. What a product is saved against.</summary>
    public string BrandId { get; init; } = string.Empty;

    /// <summary>The brand's name, as a shopper reads it.</summary>
    public string Brand { get; init; } = string.Empty;

    /// <summary>The category's key. What a product is saved against.</summary>
    public string CategoryId { get; init; } = string.Empty;

    /// <summary>The category's slug, which is what a storefront link and the catalogue filter carry.</summary>
    public string Category { get; init; } = string.Empty;

    public string? SubCategory { get; init; }
    public LocalizedDto Description { get; init; } = LocalizedDto.Empty;
    public LocalizedDto Ingredients { get; init; } = LocalizedDto.Empty;
    public LocalizedDto HowToUse { get; init; } = LocalizedDto.Empty;
    public decimal Price { get; init; }
    public decimal? OriginalPrice { get; init; }
    public decimal Rating { get; init; }
    public int ReviewsCount { get; init; }
    public List<string> Images { get; init; } = new();
    public List<VariantDto> Variants { get; init; } = new();
    public List<string>? SkinType { get; init; }
    public string? Finish { get; init; }
    public string? Coverage { get; init; }
    public string? ShadeFamily { get; init; }
    public bool IsFeatured { get; init; }
    public bool IsNewArrival { get; init; }
    public bool IsBestSeller { get; init; }
    public string Status { get; init; } = "published";
    public DateTime CreatedAt { get; init; }
}

public sealed record CategoryDto(
    string Id,
    string Slug,
    LocalizedDto Name,
    LocalizedDto Description,
    string IconName,
    string ImageUrl,
    bool Active);

public sealed record BrandDto(string Id, string Slug, string Name, string Origin, string? LogoUrl);

public sealed record BannerDto(
    string Id,
    LocalizedDto Title,
    LocalizedDto Subtitle,
    LocalizedDto Badge,
    LocalizedDto CtaText,
    string? CtaCategory,
    string ImageUrl,
    string? DiscountCode,
    bool Active,
    int Order);

public sealed record PagedProductsDto(
    IReadOnlyList<ProductDto> Products,
    int Page,
    int PageSize,
    int Total,
    int TotalPages);

public sealed class ProductSearchRequest
{
    public string? Category { get; init; }
    public List<string>? Ids { get; init; }
    public string? Brand { get; init; }
    public string? Search { get; init; }
    public string? SkinType { get; init; }
    public string? Finish { get; init; }
    public string? Coverage { get; init; }
    public string? ShadeFamily { get; init; }
    public bool InStockOnly { get; init; }
    public decimal? MinPrice { get; init; }
    public decimal? MaxPrice { get; init; }
    public string Sort { get; init; } = "featured";
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 24;

    /// <summary>published | archived | all. Only admin reads may use archived/all.</summary>
    public string Status { get; init; } = "published";

    /// <summary>Admin reads only: include each variant's concurrency <see cref="VariantDto.Version"/>.</summary>
    public bool IncludeVersions { get; init; }
}

public sealed record ShippingAddressDto(
    string FullName,
    string MobileNumber,
    string Governorate,
    string City,
    string StreetAddress,
    string? BuildingApt,
    string? DeliveryNotes);

public sealed record AddressDto(
    string Id,
    string? Label,
    string FullName,
    string MobileNumber,
    string Governorate,
    string City,
    string StreetAddress,
    string? BuildingApt,
    string? DeliveryNotes,
    bool IsDefault);

public sealed record UserDto(
    string Id,
    string Email,
    string FullName,
    string? MobileNumber,
    string Role,
    IReadOnlyList<AddressDto> Addresses,
    IReadOnlyList<string> Wishlist);

public sealed record OrderItemDto(
    string Id,
    string ProductId,
    LocalizedDto ProductName,
    string Brand,
    string VariantId,
    string VariantSku,
    LocalizedDto? ShadeName,
    string? ShadeHex,
    string? Size,
    decimal UnitPrice,
    int Quantity,
    string Image,
    int Stock);

public sealed record StatusHistoryDto(string Status, DateTime ChangedAt, string? Note);

public sealed class OrderDto
{
    public string Id { get; init; } = string.Empty;
    public string OrderNumber { get; init; } = string.Empty;
    public string? InvoiceNumber { get; init; }
    public DateTime? InvoiceIssuedAt { get; init; }
    public string? CustomerId { get; init; }
    public string? CustomerEmail { get; init; }
    public ShippingAddressDto ShippingAddress { get; init; } = new("", "", "", "", "", null, null);
    public List<OrderItemDto> Items { get; init; } = new();
    public decimal Subtotal { get; init; }
    public decimal DiscountAmount { get; init; }
    public string? DiscountCode { get; init; }
    public decimal DeliveryFee { get; init; }
    public decimal Total { get; init; }
    public string Currency { get; init; } = "EGP";
    public string PaymentMethod { get; init; } = "cash_on_delivery";
    public string PaymentStatus { get; init; } = "Unpaid";
    public DateTime? PaymentCollectedAt { get; init; }
    public decimal? PaymentCollectedAmount { get; init; }
    public string Status { get; init; } = "Pending";
    public List<StatusHistoryDto> StatusHistory { get; init; } = new();
    public bool StockRestored { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime UpdatedAt { get; init; }
}

public sealed record PagedOrdersDto(
    IReadOnlyList<OrderDto> Orders,
    int Page,
    int PageSize,
    int Total,
    int TotalPages);

public interface IProductReadQueries
{
    Task<PagedProductsDto> SearchAsync(ProductSearchRequest request, CancellationToken cancellationToken = default);

    /// <param name="adminView">
    /// Admin read: includes archived products and exposes each variant's concurrency version. Public reads pass
    /// <c>false</c> and see published products without versions.
    /// </param>
    Task<ProductDto?> GetDetailAsync(string productId, bool adminView, CancellationToken cancellationToken = default);

    /// <param name="activeOnly">Public read: only the categories the storefront shows.</param>
    Task<IReadOnlyList<CategoryDto>> GetCategoriesAsync(bool activeOnly, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BrandDto>> GetBrandsAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BannerDto>> GetBannersAsync(bool activeOnly, CancellationToken cancellationToken = default);
}

public interface IOrderReadQueries
{
    Task<OrderDto?> GetForViewerAsync(
        string orderId, string? customerId, string? guestSessionId, CancellationToken cancellationToken = default);

    Task<PagedOrdersDto> GetCustomerOrdersAsync(
        string customerId, int page, int pageSize, CancellationToken cancellationToken = default);
}

public sealed record DiscountDto(
    string Code,
    string Type,
    decimal Value,
    decimal MinOrderAmount,
    decimal? MaxDiscount,
    DateTime ExpiryDate,
    int UsageLimit,
    int CurrentUsage,
    bool Active);

/// <summary>One use of a coupon: the order it discounted and by how much.</summary>
public sealed record DiscountRedemptionDto(string OrderId, string OrderNumber, decimal Amount, DateTime RedeemedAt);

public interface IPromotionReadQueries
{
    Task<IReadOnlyList<DiscountDto>> GetDiscountsAsync(CancellationToken cancellationToken = default);

    /// <summary>The most recent redemptions of a coupon, newest first.</summary>
    Task<IReadOnlyList<DiscountRedemptionDto>> GetRedemptionsAsync(
        string code, int take, CancellationToken cancellationToken = default);
}

public sealed record LowStockItemDto(
    string ProductId,
    LocalizedDto ProductName,
    string VariantSku,
    LocalizedDto? ShadeName,
    string? Size,
    int Stock);

public sealed class AdminMetricsDto
{
    public decimal TotalSales { get; init; }
    public int TotalOrders { get; init; }
    public decimal AverageOrderValue { get; init; }
    public Dictionary<string, int> OrdersByStatus { get; init; } = new();
    public int LowStockCount { get; init; }
    public int TotalProducts { get; init; }
    public decimal CollectedRevenue { get; init; }
    public List<LowStockItemDto> LowStockItems { get; init; } = new();
}

public interface IAdminOrderReadQueries
{
    Task<OrderDto?> GetByIdAsync(string orderId, CancellationToken cancellationToken = default);

    Task<PagedOrdersDto> SearchAsync(GetAdminOrdersQuery query, CancellationToken cancellationToken = default);
}

public interface IAdminMetricsQueries
{
    Task<AdminMetricsDto> GetAsync(CancellationToken cancellationToken = default);
}
