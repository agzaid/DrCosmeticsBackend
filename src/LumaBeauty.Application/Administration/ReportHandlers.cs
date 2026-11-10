using System.Globalization;
using LumaBeauty.Application.Common;

namespace LumaBeauty.Application.Administration;

/// <summary>
/// Sales per day, week or month over a date range of the shop's calendar. Orders are counted on the day they were
/// placed; every figure is defined on the report page's footnote and in <see cref="SalesFigures"/>.
/// </summary>
public sealed class GetSalesReportQueryHandler
{
    private readonly IReportReadQueries _reads;
    private readonly IClock _clock;

    public GetSalesReportQueryHandler(IReportReadQueries reads, IClock clock)
    {
        _reads = reads;
        _clock = clock;
    }

    public async Task<Result<SalesReportDto>> HandleAsync(
        SalesReportRequest request, CancellationToken cancellationToken = default)
    {
        var window = ReportRanges.Resolve(request.Period, _clock.UtcNow);
        if (!window.IsSuccess)
        {
            return Result<SalesReportDto>.Fail(window.Error!);
        }

        var grouping = string.IsNullOrWhiteSpace(request.GroupBy) ? ReportGroupings.Day : request.GroupBy.Trim().ToLowerInvariant();
        if (grouping is not (ReportGroupings.Day or ReportGroupings.Week or ReportGroupings.Month))
        {
            return Result<SalesReportDto>.Fail(AppError.Validation(
                new Dictionary<string, string[]> { ["group"] = new[] { "Group the report by day, week or month." } },
                "Group the report by day, week or month."));
        }

        var range = window.Value!;
        var segments = range.Calendar.Segments(range.StartUtc, range.EndUtcExclusive);
        var days = (await _reads.GetDailySalesAsync(segments, cancellationToken)).ToDictionary(row => row.Day, row => row.Figures);

        var periods = new List<SalesPeriodDto>();
        var totals = SalesFigures.Zero;
        for (var day = range.From; day <= range.To;)
        {
            var end = PeriodEnd(day, grouping, range.To);
            var figures = SalesFigures.Zero;
            for (var inner = day; inner <= end; inner = inner.AddDays(1))
            {
                if (days.TryGetValue(inner, out var dayFigures))
                {
                    figures = figures.Plus(dayFigures);
                }
            }

            totals = totals.Plus(figures);
            periods.Add(new SalesPeriodDto(day, end, LabelOf(day, end, grouping), ShortLabelOf(day, grouping), figures));
            day = end.AddDays(1);
        }

        return Result<SalesReportDto>.Ok(new SalesReportDto(range.Range, grouping, periods, totals));
    }

    /// <summary>The last day of the period that starts on <paramref name="start"/>, cut at the end of the range.</summary>
    private static DateOnly PeriodEnd(DateOnly start, string grouping, DateOnly rangeEnd)
    {
        var end = grouping switch
        {
            // Weeks run Monday to Sunday.
            ReportGroupings.Week => start.AddDays(6 - (((int)start.DayOfWeek + 6) % 7)),
            ReportGroupings.Month => new DateOnly(start.Year, start.Month, DateTime.DaysInMonth(start.Year, start.Month)),
            _ => start
        };

        return end < rangeEnd ? end : rangeEnd;
    }

    private static string LabelOf(DateOnly start, DateOnly end, string grouping) => grouping switch
    {
        ReportGroupings.Week => start == end
            ? Format(start, "dd MMM yyyy")
            : start.Year == end.Year
                ? $"{Format(start, "dd MMM")} \u2013 {Format(end, "dd MMM yyyy")}"
                : $"{Format(start, "dd MMM yyyy")} \u2013 {Format(end, "dd MMM yyyy")}",
        ReportGroupings.Month => Format(start, "MMM yyyy"),
        _ => Format(start, "dd MMM yyyy")
    };

    private static string ShortLabelOf(DateOnly start, string grouping) => grouping switch
    {
        ReportGroupings.Month => Format(start, "MMM yy"),
        _ => Format(start, "dd MMM")
    };

    private static string Format(DateOnly date, string format) => date.ToString(format, CultureInfo.InvariantCulture);
}

/// <summary>Top products by units or by order value over a date range, optionally within a category and brand.</summary>
public sealed class GetProductSalesReportQueryHandler
{
    private readonly IReportReadQueries _reads;
    private readonly IClock _clock;

    public GetProductSalesReportQueryHandler(IReportReadQueries reads, IClock clock)
    {
        _reads = reads;
        _clock = clock;
    }

    public async Task<Result<ProductSalesReportDto>> HandleAsync(
        ProductSalesReportRequest request, CancellationToken cancellationToken = default)
    {
        var window = ReportRanges.Resolve(request.Period, _clock.UtcNow);
        if (!window.IsSuccess)
        {
            return Result<ProductSalesReportDto>.Fail(window.Error!);
        }

        var filterError = await ReportFilters.ValidateAsync<ProductSalesReportDto>(
            _reads, request.CategoryId, request.BrandId, cancellationToken);
        if (filterError is not null)
        {
            return filterError;
        }

        var categoryId = ReportFilters.Clean(request.CategoryId);
        var brandId = ReportFilters.Clean(request.BrandId);
        var sortBy = string.Equals(request.SortBy, ReportSorts.Units, StringComparison.OrdinalIgnoreCase)
            ? ReportSorts.Units
            : ReportSorts.Value;

        var range = window.Value!;
        var (rows, totals) = await _reads.GetProductSalesAsync(
            range.StartUtc, range.EndUtcExclusive, categoryId, brandId, sortBy == ReportSorts.Units, request.Limit, cancellationToken);

        var shown = rows
            .Select(row => new ProductSalesRowDto(
                row.ProductId,
                row.Name,
                row.Brand,
                row.Category,
                row.Units,
                row.OrderValue,
                totals.OrderValue == 0m ? 0m : Math.Round(row.OrderValue / totals.OrderValue * 100m, 2, MidpointRounding.AwayFromZero)))
            .ToList();

        return Result<ProductSalesReportDto>.Ok(
            new ProductSalesReportDto(range.Range, sortBy, categoryId, brandId, shown, totals));
    }
}

/// <summary>Coupons redeemed over a date range: how often, what they cost and what the orders using them were worth.</summary>
public sealed class GetCouponReportQueryHandler
{
    private readonly IReportReadQueries _reads;
    private readonly IClock _clock;

    public GetCouponReportQueryHandler(IReportReadQueries reads, IClock clock)
    {
        _reads = reads;
        _clock = clock;
    }

    public async Task<Result<CouponReportDto>> HandleAsync(
        CouponReportRequest request, CancellationToken cancellationToken = default)
    {
        var window = ReportRanges.Resolve(request.Period, _clock.UtcNow);
        if (!window.IsSuccess)
        {
            return Result<CouponReportDto>.Fail(window.Error!);
        }

        var range = window.Value!;
        var usage = await _reads.GetCouponUsageAsync(range.StartUtc, range.EndUtcExclusive, cancellationToken);
        var coupons = (await _reads.GetCouponsAsync(usage.Select(row => row.Code).ToList(), cancellationToken))
            .ToDictionary(coupon => coupon.Code, StringComparer.Ordinal);

        var now = _clock.UtcNow;
        var rows = new List<CouponReportRowDto>();
        foreach (var row in usage)
        {
            if (!coupons.TryGetValue(row.Code, out var coupon))
            {
                continue;
            }

            rows.Add(new CouponReportRowDto(
                row.Code,
                coupon.Type,
                coupon.Value,
                row.Redemptions,
                row.CancelledRedemptions,
                row.DiscountGiven,
                row.OrdersCounted,
                row.OrdersCounted == 0 ? 0m : Math.Round(row.OrderValue / row.OrdersCounted, 2, MidpointRounding.AwayFromZero),
                StateOf(coupon, now),
                coupon.ExpiryDate,
                coupon.UsageLimit,
                coupon.CurrentUsage));
        }

        return Result<CouponReportDto>.Ok(new CouponReportDto(
            range.Range,
            rows.OrderByDescending(row => row.Redemptions).ThenBy(row => row.Code, StringComparer.Ordinal).ToList(),
            rows.Sum(row => row.Redemptions),
            rows.Sum(row => row.DiscountGiven)));
    }

    private static ReportCouponState StateOf(DiscountDto coupon, DateTime nowUtc) =>
        !coupon.Active ? ReportCouponState.SwitchedOff
        : coupon.ExpiryDate <= nowUtc ? ReportCouponState.Expired
        : coupon.UsageLimit > 0 && coupon.CurrentUsage >= coupon.UsageLimit ? ReportCouponState.UsedUp
        : ReportCouponState.Live;
}

/// <summary>
/// What is on the shelves right now, valued at the selling price (the data holds no cost price). Archived products and
/// switched-off variants are not for sale and are left out.
/// </summary>
public sealed class GetStockReportQueryHandler
{
    private readonly IReportReadQueries _reads;

    public GetStockReportQueryHandler(IReportReadQueries reads) => _reads = reads;

    public async Task<Result<StockReportDto>> HandleAsync(
        StockReportRequest request, CancellationToken cancellationToken = default)
    {
        var filterError = await ReportFilters.ValidateAsync<StockReportDto>(
            _reads, request.CategoryId, request.BrandId, cancellationToken);
        if (filterError is not null)
        {
            return filterError;
        }

        var categoryId = ReportFilters.Clean(request.CategoryId);
        var brandId = ReportFilters.Clean(request.BrandId);
        var variants = await _reads.GetStockAsync(categoryId, brandId, cancellationToken);

        static bool IsLow(StockVariantRow variant) => variant.Stock > 0 && variant.Stock <= ReportLimits.LowStockThreshold;

        var products = variants
            .GroupBy(variant => variant.ProductId, StringComparer.Ordinal)
            .Select(group =>
            {
                var first = group.First();
                return new StockProductRowDto(
                    first.ProductId,
                    first.ProductName,
                    first.Brand,
                    first.Category,
                    group.Count(),
                    group.Sum(variant => variant.Stock),
                    group.Sum(variant => variant.Stock * variant.Price),
                    group.Count(IsLow),
                    group.Count(variant => variant.Stock == 0));
            })
            .ToList();

        var low = variants.Where(IsLow).OrderBy(variant => variant.Stock).ThenBy(variant => variant.ProductName.En, StringComparer.Ordinal)
            .ThenBy(variant => variant.Sku, StringComparer.Ordinal).ToList();
        var outOfStock = variants.Where(variant => variant.Stock == 0).OrderBy(variant => variant.ProductName.En, StringComparer.Ordinal)
            .ThenBy(variant => variant.Sku, StringComparer.Ordinal).ToList();

        var totals = new StockTotalsDto(
            products.Count,
            variants.Count,
            variants.Sum(variant => variant.Stock),
            variants.Sum(variant => variant.Stock * variant.Price),
            low.Count,
            outOfStock.Count);

        return Result<StockReportDto>.Ok(
            new StockReportDto(categoryId, brandId, products, variants, low, outOfStock, totals));
    }
}

/// <summary>The categories and brands the report filters offer.</summary>
public sealed class GetReportFilterOptionsQueryHandler
{
    private readonly IReportReadQueries _reads;

    public GetReportFilterOptionsQueryHandler(IReportReadQueries reads) => _reads = reads;

    public Task<ReportFilterOptions> HandleAsync(CancellationToken cancellationToken = default) =>
        _reads.GetFilterOptionsAsync(cancellationToken);
}

internal static class ReportFilters
{
    public static string? Clean(string? id) => string.IsNullOrWhiteSpace(id) ? null : id.Trim();

    /// <summary>A failure when a filter names a category or brand that does not exist; null when the filters are fine.</summary>
    public static async Task<Result<T>?> ValidateAsync<T>(
        IReportReadQueries reads, string? categoryId, string? brandId, CancellationToken cancellationToken)
    {
        var category = Clean(categoryId);
        var brand = Clean(brandId);
        if (category is null && brand is null)
        {
            return null;
        }

        var options = await reads.GetFilterOptionsAsync(cancellationToken);
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);

        if (category is not null && options.Categories.All(option => option.Id != category))
        {
            errors["category"] = new[] { "That category does not exist." };
        }

        if (brand is not null && options.Brands.All(option => option.Id != brand))
        {
            errors["brand"] = new[] { "That brand does not exist." };
        }

        return errors.Count == 0 ? null : Result<T>.Fail(AppError.Validation(errors, "Choose a category and brand from the lists."));
    }
}
