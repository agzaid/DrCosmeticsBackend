using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Catalog;
using LumaBeauty.Domain.Orders;
using LumaBeauty.Domain.Promotions;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.ReadQueries;

/// <summary>
/// The business reports' data. Everything is summed by SQL Server; the application only receives one row per shop
/// day, product or coupon. Money columns are decimal(18,2), so the sums are exact.
/// </summary>
public sealed class ReportReadQueries : IReportReadQueries
{
    private readonly ApplicationDbContext _db;

    public ReportReadQueries(ApplicationDbContext db) => _db = db;

    public async Task<IReadOnlyList<DailySalesRow>> GetDailySalesAsync(
        IReadOnlyList<UtcOffsetSegment> segments, CancellationToken cancellationToken = default)
    {
        var days = new Dictionary<DateOnly, SalesFigures>();

        foreach (var segment in segments)
        {
            var start = segment.StartUtc;
            var end = segment.EndUtcExclusive;
            var offset = segment.OffsetMinutes;

            // Inside a segment the shop's offset is constant, so the shop's day is the date of (UTC + offset).
            var orders = await _db.Orders
                .AsNoTracking()
                .Where(order => order.CreatedAtUtc >= start && order.CreatedAtUtc < end)
                .GroupBy(order => order.CreatedAtUtc.AddMinutes(offset).Date)
                .Select(group => new
                {
                    Day = group.Key,
                    Orders = group.Count(order => order.Status != FulfillmentStatus.Cancelled),
                    Gross = group.Sum(order => order.Status != FulfillmentStatus.Cancelled ? order.Subtotal : 0m),
                    Discounts = group.Sum(order => order.Status != FulfillmentStatus.Cancelled ? order.DiscountAmount : 0m),
                    Delivery = group.Sum(order => order.Status != FulfillmentStatus.Cancelled ? order.DeliveryFee : 0m),
                    Value = group.Sum(order => order.Status != FulfillmentStatus.Cancelled ? order.Total : 0m),
                    Cancelled = group.Count(order => order.Status == FulfillmentStatus.Cancelled),
                    CancelledValue = group.Sum(order => order.Status == FulfillmentStatus.Cancelled ? order.Total : 0m),
                    Cash = group.Sum(order => order.PaymentStatus == PaymentStatus.Collected
                        ? order.PaymentCollectedAmount ?? 0m
                        : 0m)
                })
                .ToListAsync(cancellationToken);

            var units = await _db.OrderItems
                .AsNoTracking()
                .Where(item => item.Order!.CreatedAtUtc >= start
                    && item.Order.CreatedAtUtc < end
                    && item.Order.Status != FulfillmentStatus.Cancelled)
                .GroupBy(item => item.Order!.CreatedAtUtc.AddMinutes(offset).Date)
                .Select(group => new { Day = group.Key, Units = group.Sum(item => item.Quantity) })
                .ToListAsync(cancellationToken);

            foreach (var row in orders)
            {
                Add(days, DateOnly.FromDateTime(row.Day), new SalesFigures(
                    row.Orders, 0, row.Gross, row.Discounts, row.Delivery, row.Value, row.Cancelled, row.CancelledValue, row.Cash));
            }

            foreach (var row in units)
            {
                Add(days, DateOnly.FromDateTime(row.Day), SalesFigures.Zero with { Units = row.Units });
            }
        }

        return days
            .OrderBy(entry => entry.Key)
            .Select(entry => new DailySalesRow(entry.Key, entry.Value))
            .ToList();
    }

    private static void Add(Dictionary<DateOnly, SalesFigures> days, DateOnly day, SalesFigures figures) =>
        days[day] = days.TryGetValue(day, out var existing) ? existing.Plus(figures) : figures;

    public async Task<(IReadOnlyList<ProductSalesRow> Rows, ProductSalesTotals Totals)> GetProductSalesAsync(
        DateTime startUtc,
        DateTime endUtcExclusive,
        string? categorySlug,
        string? brandSlug,
        bool byUnits,
        int? limit,
        CancellationToken cancellationToken = default)
    {
        var lines =
            from item in _db.OrderItems.AsNoTracking()
            join order in _db.Orders.AsNoTracking() on item.OrderId equals order.Id
            join product in _db.Products.AsNoTracking() on item.ProductId equals product.Id
            where order.CreatedAtUtc >= startUtc
                && order.CreatedAtUtc < endUtcExclusive
                && order.Status != FulfillmentStatus.Cancelled
                && (categorySlug == null || product.Category!.Slug == categorySlug)
                && (brandSlug == null || product.Brand!.Slug == brandSlug)
            select new
            {
                ProductId = product.Id,
                NameEn = product.Name.En,
                NameAr = product.Name.Ar,
                Brand = product.Brand!.Name,
                CategoryEn = product.Category!.Name.En,
                CategoryAr = product.Category.Name.Ar,
                item.Quantity,
                Value = item.UnitPrice * item.Quantity
            };

        var grouped = lines
            .GroupBy(line => new { line.ProductId, line.NameEn, line.NameAr, line.Brand, line.CategoryEn, line.CategoryAr })
            .Select(group => new
            {
                group.Key.ProductId,
                group.Key.NameEn,
                group.Key.NameAr,
                group.Key.Brand,
                group.Key.CategoryEn,
                group.Key.CategoryAr,
                Units = group.Sum(line => line.Quantity),
                Value = group.Sum(line => line.Value)
            });

        var ordered = byUnits
            ? grouped
                .OrderByDescending(row => row.Units).ThenByDescending(row => row.Value)
                .ThenBy(row => row.NameEn).ThenBy(row => row.ProductId)
            : grouped
                .OrderByDescending(row => row.Value).ThenByDescending(row => row.Units)
                .ThenBy(row => row.NameEn).ThenBy(row => row.ProductId);

        var rows = await (limit is { } take ? ordered.Take(take) : ordered).ToListAsync(cancellationToken);

        var totals = await lines
            .GroupBy(_ => 1)
            .Select(group => new
            {
                Products = group.Select(line => line.ProductId).Distinct().Count(),
                Units = group.Sum(line => line.Quantity),
                Value = group.Sum(line => line.Value)
            })
            .FirstOrDefaultAsync(cancellationToken);

        return (
            rows.Select(row => new ProductSalesRow(
                    row.ProductId,
                    new LocalizedDto(row.NameEn, row.NameAr),
                    row.Brand,
                    new LocalizedDto(row.CategoryEn, row.CategoryAr),
                    row.Units,
                    row.Value))
                .ToList(),
            totals is null ? new ProductSalesTotals(0, 0, 0m) : new ProductSalesTotals(totals.Products, totals.Units, totals.Value));
    }

    public async Task<IReadOnlyList<CouponUsageRow>> GetCouponUsageAsync(
        DateTime startUtc, DateTime endUtcExclusive, CancellationToken cancellationToken = default)
    {
        var rows = await (
                from redemption in _db.DiscountRedemptions.AsNoTracking()
                join order in _db.Orders.AsNoTracking() on redemption.OrderId equals order.Id
                where redemption.RedeemedAtUtc >= startUtc && redemption.RedeemedAtUtc < endUtcExclusive
                group new { redemption.Amount, order.Total, order.Status } by redemption.Code into usage
                select new
                {
                    Code = usage.Key,
                    Redemptions = usage.Count(),
                    Cancelled = usage.Count(line => line.Status == FulfillmentStatus.Cancelled),
                    Discount = usage.Sum(line => line.Status != FulfillmentStatus.Cancelled ? line.Amount : 0m),
                    Counted = usage.Count(line => line.Status != FulfillmentStatus.Cancelled),
                    Value = usage.Sum(line => line.Status != FulfillmentStatus.Cancelled ? line.Total : 0m)
                })
            .OrderByDescending(row => row.Redemptions)
            .ThenBy(row => row.Code)
            .ToListAsync(cancellationToken);

        return rows
            .Select(row => new CouponUsageRow(row.Code, row.Redemptions, row.Cancelled, row.Discount, row.Counted, row.Value))
            .ToList();
    }

    public async Task<IReadOnlyList<DiscountDto>> GetCouponsAsync(
        IReadOnlyCollection<string> codes, CancellationToken cancellationToken = default)
    {
        var wanted = codes.ToList();
        var rows = await _db.DiscountCodes
            .AsNoTracking()
            .Where(discount => wanted.Contains(discount.Code))
            .ToListAsync(cancellationToken);

        return rows
            .Select(row => new DiscountDto(
                row.Code,
                row.Type == DiscountType.Percentage ? "percentage" : "fixed",
                row.Value,
                row.MinOrderAmount,
                row.MaxDiscount,
                DateTime.SpecifyKind(row.ExpiryDateUtc, DateTimeKind.Utc),
                row.UsageLimit,
                row.CurrentUsage,
                row.IsActive))
            .ToList();
    }

    public async Task<IReadOnlyList<StockVariantRow>> GetStockAsync(
        string? categorySlug, string? brandSlug, CancellationToken cancellationToken = default)
    {
        var rows = await _db.ProductVariants
            .AsNoTracking()
            .Where(variant => variant.IsActive
                && variant.Product!.Status != ProductStatus.Archived
                && (categorySlug == null || variant.Product.Category!.Slug == categorySlug)
                && (brandSlug == null || variant.Product.Brand!.Slug == brandSlug))
            .OrderBy(variant => variant.Product!.Name.En)
            .ThenBy(variant => variant.ProductId)
            .ThenBy(variant => variant.SortOrder)
            .ThenBy(variant => variant.Sku)
            .Select(variant => new
            {
                variant.ProductId,
                NameEn = variant.Product!.Name.En,
                NameAr = variant.Product.Name.Ar,
                Brand = variant.Product.Brand!.Name,
                CategoryEn = variant.Product.Category!.Name.En,
                CategoryAr = variant.Product.Category.Name.Ar,
                variant.Sku,
                ShadeEn = variant.ShadeName != null ? variant.ShadeName.En : null,
                ShadeAr = variant.ShadeName != null ? variant.ShadeName.Ar : null,
                variant.Size,
                variant.Price,
                variant.Stock
            })
            .ToListAsync(cancellationToken);

        return rows
            .Select(row => new StockVariantRow(
                row.ProductId,
                new LocalizedDto(row.NameEn, row.NameAr),
                row.Brand,
                new LocalizedDto(row.CategoryEn, row.CategoryAr),
                row.Sku,
                row.ShadeEn is null && row.ShadeAr is null
                    ? null
                    : new LocalizedDto(row.ShadeEn ?? string.Empty, row.ShadeAr ?? string.Empty),
                row.Size,
                row.Price,
                row.Stock))
            .ToList();
    }

    public async Task<ReportFilterOptions> GetFilterOptionsAsync(CancellationToken cancellationToken = default)
    {
        var categories = await _db.Categories
            .AsNoTracking()
            .OrderBy(category => category.SortOrder)
            .ThenBy(category => category.Name.En)
            .Select(category => new ReportOption(category.Slug, category.Name.En))
            .ToListAsync(cancellationToken);

        var brands = await _db.Brands
            .AsNoTracking()
            .OrderBy(brand => brand.Name)
            .Select(brand => new ReportOption(brand.Slug, brand.Name))
            .ToListAsync(cancellationToken);

        return new ReportFilterOptions(categories, brands);
    }
}
