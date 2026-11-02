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
}
