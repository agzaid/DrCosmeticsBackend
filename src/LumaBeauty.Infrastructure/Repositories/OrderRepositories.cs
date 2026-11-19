using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Inventory;
using LumaBeauty.Domain.Orders;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.Repositories;

public sealed class OrderRepository : IOrderRepository
{
    private readonly ApplicationDbContext _db;

    public OrderRepository(ApplicationDbContext db) => _db = db;

    public async Task AddAsync(Order order, CancellationToken cancellationToken = default) =>
        await _db.Orders.AddAsync(order, cancellationToken);

    public Task<Order?> GetByIdAsync(string orderId, CancellationToken cancellationToken = default) =>
        _db.Orders
            .Include(order => order.Items)
            .Include(order => order.StatusHistory)
            .FirstOrDefaultAsync(order => order.Id == orderId, cancellationToken);

    public Task<Order?> GetByNumberAsync(string orderNumber, CancellationToken cancellationToken = default) =>
        _db.Orders
            .AsNoTracking()
            .Include(order => order.Items)
            .Include(order => order.StatusHistory)
            .FirstOrDefaultAsync(order => order.OrderNumber == orderNumber, cancellationToken);

    public Task<int> TryMarkCancelledAsync(
        string orderId, DateTime nowUtc, CancellationToken cancellationToken = default) =>
        _db.Orders
            .Where(order =>
                order.Id == orderId
                && (order.Status == FulfillmentStatus.Pending || order.Status == FulfillmentStatus.Confirmed)
                && order.PaymentStatus == PaymentStatus.Unpaid
                && !order.StockRestored)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(order => order.Status, FulfillmentStatus.Cancelled)
                    .SetProperty(order => order.StockRestored, true)
                    .SetProperty(order => order.UpdatedAtUtc, nowUtc),
                cancellationToken);

    public Task<int> TryTransitionStatusAsync(
        string orderId,
        FulfillmentStatus from,
        FulfillmentStatus to,
        DateTime nowUtc,
        CancellationToken cancellationToken = default) =>
        _db.Orders
            .Where(order => order.Id == orderId && order.Status == from)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(order => order.Status, to)
                    .SetProperty(order => order.UpdatedAtUtc, nowUtc),
                cancellationToken);

    public Task<int> TryCollectPaymentAsync(
        string orderId,
        decimal amount,
        string actorId,
        DateTime nowUtc,
        CancellationToken cancellationToken = default) =>
        _db.Orders
            .Where(order =>
                order.Id == orderId
                && order.PaymentStatus == PaymentStatus.Unpaid
                && (order.Status == FulfillmentStatus.Shipped
                    || order.Status == FulfillmentStatus.OutForDelivery
                    || order.Status == FulfillmentStatus.Delivered))
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(order => order.PaymentStatus, PaymentStatus.Collected)
                    .SetProperty(order => order.PaymentCollectedAtUtc, nowUtc)
                    .SetProperty(order => order.PaymentCollectedBy, actorId)
                    .SetProperty(order => order.PaymentCollectedAmount, amount)
                    .SetProperty(order => order.UpdatedAtUtc, nowUtc),
                cancellationToken);

    public async Task AddStatusHistoryAsync(
        OrderStatusHistory history, CancellationToken cancellationToken = default) =>
        await _db.OrderStatusHistory.AddAsync(history, cancellationToken);
}

public sealed class InventoryRepository : IInventoryRepository
{
    private readonly ApplicationDbContext _db;

    public InventoryRepository(ApplicationDbContext db) => _db = db;

    public async Task AddAdjustmentAsync(
        InventoryAdjustment adjustment, CancellationToken cancellationToken = default) =>
        await _db.InventoryAdjustments.AddAsync(adjustment, cancellationToken);
}

public sealed class DiscountRepository : IDiscountRepository
{
    private readonly ApplicationDbContext _db;

    public DiscountRepository(ApplicationDbContext db) => _db = db;

    public Task<Domain.Promotions.DiscountCode?> GetByCodeAsync(
        string code, CancellationToken cancellationToken = default) =>
        _db.DiscountCodes
            .AsNoTracking()
            .FirstOrDefaultAsync(discount => discount.Code == code, cancellationToken);

    public Task<Domain.Promotions.DiscountCode?> GetForUpdateAsync(
        string code, CancellationToken cancellationToken = default) =>
        _db.DiscountCodes.FirstOrDefaultAsync(discount => discount.Code == code, cancellationToken);

    public Task<bool> ExistsAsync(string code, CancellationToken cancellationToken = default) =>
        _db.DiscountCodes.AnyAsync(discount => discount.Code == code, cancellationToken);

    public async Task AddAsync(
        Domain.Promotions.DiscountCode discount, CancellationToken cancellationToken = default) =>
        await _db.DiscountCodes.AddAsync(discount, cancellationToken);

    public Task<int> TryRedeemAsync(
        string code, DateTime nowUtc, CancellationToken cancellationToken = default) =>
        _db.DiscountCodes
            .Where(discount =>
                discount.Code == code
                && discount.IsActive
                && discount.ExpiryDateUtc > nowUtc
                && (discount.UsageLimit == 0 || discount.CurrentUsage < discount.UsageLimit))
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(
                    discount => discount.CurrentUsage, discount => discount.CurrentUsage + 1),
                cancellationToken);

    public async Task AddRedemptionAsync(
        Domain.Promotions.DiscountRedemption redemption, CancellationToken cancellationToken = default) =>
        await _db.DiscountRedemptions.AddAsync(redemption, cancellationToken);
}
