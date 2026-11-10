using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Promotions;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.ReadQueries;

public sealed class PromotionReadQueries : IPromotionReadQueries
{
    private readonly ApplicationDbContext _db;

    public PromotionReadQueries(ApplicationDbContext db) => _db = db;

    public async Task<IReadOnlyList<DiscountDto>> GetDiscountsAsync(
        CancellationToken cancellationToken = default)
    {
        var rows = await _db.DiscountCodes
            .AsNoTracking()
            .OrderBy(discount => discount.Code)
            .Select(discount => new
            {
                discount.Code,
                discount.Type,
                discount.Value,
                discount.MinOrderAmount,
                discount.MaxDiscount,
                discount.ExpiryDateUtc,
                discount.UsageLimit,
                discount.CurrentUsage,
                discount.IsActive
            })
            .ToListAsync(cancellationToken);

        return rows.Select(row => new DiscountDto(
                row.Code,
                row.Type == DiscountType.Percentage ? "percentage" : "fixed",
                row.Value,
                row.MinOrderAmount,
                row.MaxDiscount,
                row.ExpiryDateUtc.Kind == DateTimeKind.Utc
                    ? row.ExpiryDateUtc
                    : DateTime.SpecifyKind(row.ExpiryDateUtc, DateTimeKind.Utc),
                row.UsageLimit,
                row.CurrentUsage,
                row.IsActive))
            .ToList();
    }

    public async Task<IReadOnlyList<DiscountRedemptionDto>> GetRedemptionsAsync(
        string code, int take, CancellationToken cancellationToken = default)
    {
        var rows = await (
                from redemption in _db.DiscountRedemptions.AsNoTracking()
                join order in _db.Orders.AsNoTracking() on redemption.OrderId equals order.Id
                where redemption.Code == code
                orderby redemption.RedeemedAtUtc descending, redemption.Id descending
                select new { redemption.OrderId, order.OrderNumber, redemption.Amount, redemption.RedeemedAtUtc })
            .Take(take)
            .ToListAsync(cancellationToken);

        return rows.Select(row => new DiscountRedemptionDto(
                row.OrderId,
                row.OrderNumber,
                row.Amount,
                DateTime.SpecifyKind(row.RedeemedAtUtc, DateTimeKind.Utc)))
            .ToList();
    }
}
