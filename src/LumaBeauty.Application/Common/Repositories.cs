using LumaBeauty.Domain.Catalog;
using LumaBeauty.Domain.Common;
using LumaBeauty.Domain.Customers;
using LumaBeauty.Domain.Inventory;
using LumaBeauty.Domain.Orders;
using LumaBeauty.Domain.Promotions;

namespace LumaBeauty.Application.Common;

/// <summary>Checkout-facing projection: never exposes EF entities across the boundary.</summary>
public sealed record CheckoutVariantInfo(
    string ProductId,
    string VariantId,
    string Sku,
    LocalizedText ProductName,
    string Brand,
    LocalizedText? ShadeName,
    string? ShadeHex,
    string? Size,
    decimal Price,
    int Stock,
    bool VariantActive,
    bool ProductPublished,
    string Image);

public interface IProductRepository
{
    Task<Product?> GetByIdAsync(string productId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CheckoutVariantInfo>> GetCheckoutVariantsAsync(
        IReadOnlyCollection<string> variantIds, CancellationToken cancellationToken = default);

    Task<bool> SkuExistsAsync(string sku, string? exceptVariantId, CancellationToken cancellationToken = default);

    Task<Brand?> FindBrandAsync(string brandIdOrName, CancellationToken cancellationToken = default);

    Task<Category?> FindCategoryAsync(string categoryId, CancellationToken cancellationToken = default);

    Task AddAsync(Product product, CancellationToken cancellationToken = default);

    /// <summary>
    /// Conditional deduction: succeeds only when the variant is active and has enough stock. Returns the
    /// exact stock before and after taken from the same atomic statement (so the audit row stays correct
    /// under concurrency), or <c>null</c> when nothing was deducted.
    /// </summary>
    Task<StockMovement?> TryDeductStockAsync(
        string variantId, int quantity, DateTime nowUtc, CancellationToken cancellationToken = default);

    /// <summary>Admin adjustment: atomic delta or version-guarded absolute set. Never overwrites concurrent deductions.</summary>
    Task<StockAdjustOutcome> TryAdjustStockAsync(
        string productId,
        string variantId,
        int? delta,
        int? newStock,
        byte[]? expectedVersion,
        DateTime nowUtc,
        CancellationToken cancellationToken = default);
}

public readonly record struct StockMovement(int PreviousStock, int NewStock);

public enum StockAdjustStatus
{
    Applied,
    NotFound,
    Conflict
}

public sealed record StockAdjustOutcome(StockAdjustStatus Status, InventoryAdjustResult? Result = null);

public interface IOrderRepository
{
    Task AddAsync(Order order, CancellationToken cancellationToken = default);

    Task<Order?> GetByIdAsync(string orderId, CancellationToken cancellationToken = default);

    Task<Order?> GetByNumberAsync(string orderNumber, CancellationToken cancellationToken = default);

    /// <summary>Guarded cancellation: only Pending/Confirmed, unpaid, not yet restored.</summary>
    Task<int> TryMarkCancelledAsync(string orderId, DateTime nowUtc, CancellationToken cancellationToken = default);

    /// <summary>Guarded fulfilment transition from a known state. Returns rows affected.</summary>
    Task<int> TryTransitionStatusAsync(
        string orderId,
        FulfillmentStatus from,
        FulfillmentStatus to,
        DateTime nowUtc,
        CancellationToken cancellationToken = default);

    /// <summary>Guarded COD collection: only unpaid orders that are shipped or delivered.</summary>
    Task<int> TryCollectPaymentAsync(
        string orderId,
        decimal amount,
        string actorId,
        DateTime nowUtc,
        CancellationToken cancellationToken = default);

    Task AddStatusHistoryAsync(OrderStatusHistory history, CancellationToken cancellationToken = default);
}

public interface IDiscountRepository
{
    Task<DiscountCode?> GetByCodeAsync(string code, CancellationToken cancellationToken = default);

    Task<DiscountCode?> GetForUpdateAsync(string code, CancellationToken cancellationToken = default);

    Task<bool> ExistsAsync(string code, CancellationToken cancellationToken = default);

    Task AddAsync(DiscountCode discount, CancellationToken cancellationToken = default);

    /// <summary>Conditional usage increment guarded by active/expiry/limit. Returns rows affected.</summary>
    Task<int> TryRedeemAsync(string code, DateTime nowUtc, CancellationToken cancellationToken = default);

    Task AddRedemptionAsync(DiscountRedemption redemption, CancellationToken cancellationToken = default);
}

public interface IInventoryRepository
{
    Task AddAdjustmentAsync(InventoryAdjustment adjustment, CancellationToken cancellationToken = default);
}

public sealed record InventoryAdjustResult(string ProductId, string VariantId, int PreviousStock, int NewStock);

public interface ICustomerAddressRepository
{
    Task<IReadOnlyList<CustomerAddress>> GetByUserAsync(string userId, CancellationToken cancellationToken = default);
    Task<CustomerAddress?> GetAsync(string id, string userId, CancellationToken cancellationToken = default);
    Task<bool> AnyAsync(string userId, CancellationToken cancellationToken = default);
    Task AddAsync(CustomerAddress address, CancellationToken cancellationToken = default);
    Task ClearDefaultAsync(string userId, CancellationToken cancellationToken = default);
    void Remove(CustomerAddress address);
}

public interface IBannerRepository
{
    Task<IReadOnlyList<PromotionalBanner>> GetAllAsync(CancellationToken cancellationToken = default);
    Task<bool> ExistsAsync(string bannerId, CancellationToken cancellationToken = default);
    Task AddAsync(PromotionalBanner banner, CancellationToken cancellationToken = default);

    /// <summary>The banner, tracked for changes, or null when there is no such banner.</summary>
    Task<PromotionalBanner?> GetForUpdateAsync(string bannerId, CancellationToken cancellationToken = default);

    void Remove(PromotionalBanner banner);
}

public interface IWishlistRepository
{
    Task<IReadOnlyList<string>> GetProductIdsAsync(string userId, CancellationToken cancellationToken = default);
    Task<bool> ExistsAsync(string userId, string productId, CancellationToken cancellationToken = default);
    Task<bool> ProductExistsAsync(string productId, CancellationToken cancellationToken = default);
    Task AddAsync(WishlistItem item, CancellationToken cancellationToken = default);
    Task<bool> RemoveAsync(string userId, string productId, CancellationToken cancellationToken = default);
}

public enum IdempotencyOutcomeKind
{
    Acquired,
    Replay,
    PayloadConflict,
    InProgress
}

public sealed record IdempotencyOutcome(IdempotencyOutcomeKind Kind, string? RecordId, string? OrderId);

public interface IIdempotencyStore
{
    /// <summary>Reserves the (scope, key) pair before any inventory mutation.</summary>
    Task<IdempotencyOutcome> ReserveAsync(
        string scope, string key, string fingerprint, CancellationToken cancellationToken = default);

    /// <summary>Marks the reservation completed. Must run inside the checkout transaction.</summary>
    Task CompleteAsync(string recordId, string orderId, CancellationToken cancellationToken = default);

    /// <summary>Removes a reservation after a failed attempt so the same key is retryable.</summary>
    Task ReleaseAsync(string recordId, CancellationToken cancellationToken = default);

    /// <summary>Returns the committed order id for a (scope, key) pair, if any.</summary>
    Task<string?> FindOrderIdAsync(string scope, string key, CancellationToken cancellationToken = default);
}

public sealed record GuestSessionTicket(string SessionId, string Secret);

public interface IGuestSessionStore
{
    Task<GuestSessionTicket> CreateAsync(TimeSpan lifetime, CancellationToken cancellationToken = default);
    Task<string?> ResolveAsync(string secret, CancellationToken cancellationToken = default);
    Task RevokeAsync(string secret, CancellationToken cancellationToken = default);

    /// <summary>
    /// Makes sure an active session lasts at least <paramref name="lifetime"/> from now, so an order placed late
    /// in a session's life is still readable for the full retention period (D-GUEST-4). Returns the session's
    /// resulting expiry, or <c>null</c> when it no longer exists or was revoked.
    /// </summary>
    Task<DateTime?> RenewAsync(string sessionId, TimeSpan lifetime, CancellationToken cancellationToken = default);
}
