using LumaBeauty.Application.Common;

namespace LumaBeauty.Application.Administration;

/// <summary>Limits shared by the business reports.</summary>
public static class ReportLimits
{
    /// <summary>The longest date range a report accepts, in days (a leap year).</summary>
    public const int MaxRangeDays = 366;

    /// <summary>How many products the products report page shows.</summary>
    public const int ProductRows = 50;

    /// <summary>A variant with this many units or fewer (but at least one) is "low on stock".</summary>
    public const int LowStockThreshold = 5;

    /// <summary>The range a report opens with when nothing was asked for: today and the 29 days before it.</summary>
    public const int DefaultRangeDays = 30;
}

/// <summary>
/// The date range a report was asked for, exactly as typed. <paramref name="Submitted"/> is true when the request
/// came from the range form (an empty field is then a mistake to explain); false for a first visit, which gets the
/// default range. Days are calendar days in <paramref name="StoreTimeZone"/>, the shop's time zone.
/// </summary>
public sealed record ReportPeriodInput(string? From, string? To, bool Submitted, TimeZoneInfo StoreTimeZone);

/// <summary>The range a report covers, in the shop's calendar (both days included).</summary>
public sealed record ReportRangeDto(DateOnly From, DateOnly To)
{
    public int Days => To.DayNumber - From.DayNumber + 1;
}

public static class ReportGroupings
{
    public const string Day = "day";
    public const string Week = "week";
    public const string Month = "month";
}

public static class ReportSorts
{
    public const string Units = "units";
    public const string Value = "value";
}

public static class ReportKinds
{
    public const string Sales = "sales";
    public const string Products = "products";
    public const string Coupons = "coupons";
    public const string Stock = "stock";
}

public sealed record ReportOption(string Id, string Label);

/// <summary>What the category and brand filters can be set to.</summary>
public sealed record ReportFilterOptions(IReadOnlyList<ReportOption> Categories, IReadOnlyList<ReportOption> Brands);

/// <summary>A downloadable report: bytes ready to send, with the file name that says what is inside.</summary>
public sealed record ReportFileDto(string FileName, string ContentType, byte[] Content);

/// <summary>
/// The measures of a sales period. Orders, units, sales, discounts, delivery and order value count orders that are not
/// cancelled; cancelled orders are kept apart; cash is what was collected on delivery for orders placed in the period.
/// </summary>
public sealed record SalesFigures(
    int Orders,
    int Units,
    decimal GrossSales,
    decimal Discounts,
    decimal DeliveryFees,
    decimal OrderValue,
    int CancelledOrders,
    decimal CancelledValue,
    decimal CashCollected)
{
    public static SalesFigures Zero { get; } = new(0, 0, 0m, 0m, 0m, 0m, 0, 0m, 0m);

    public decimal AverageOrderValue =>
        Orders == 0 ? 0m : Math.Round(OrderValue / Orders, 2, MidpointRounding.AwayFromZero);

    public SalesFigures Plus(SalesFigures other) => new(
        Orders + other.Orders,
        Units + other.Units,
        GrossSales + other.GrossSales,
        Discounts + other.Discounts,
        DeliveryFees + other.DeliveryFees,
        OrderValue + other.OrderValue,
        CancelledOrders + other.CancelledOrders,
        CancelledValue + other.CancelledValue,
        CashCollected + other.CashCollected);
}

/// <summary>The sales of one calendar day of the shop.</summary>
public sealed record DailySalesRow(DateOnly Day, SalesFigures Figures);

/// <summary>
/// A stretch of time in which the shop's UTC offset does not change. A day that contains a daylight-saving change is
/// split across two segments, which is how SQL can group by the shop's day with a plain offset.
/// </summary>
public sealed record UtcOffsetSegment(DateTime StartUtc, DateTime EndUtcExclusive, int OffsetMinutes);

public sealed record SalesPeriodDto(DateOnly Start, DateOnly End, string Label, string ShortLabel, SalesFigures Figures);

public sealed record SalesReportDto(
    ReportRangeDto Range,
    string GroupBy,
    IReadOnlyList<SalesPeriodDto> Periods,
    SalesFigures Totals);

public sealed record ProductSalesRow(
    string ProductId,
    LocalizedDto Name,
    string Brand,
    LocalizedDto Category,
    int Units,
    decimal OrderValue);

public sealed record ProductSalesTotals(int Products, int Units, decimal OrderValue);

public sealed record ProductSalesRowDto(
    string ProductId,
    LocalizedDto Name,
    string Brand,
    LocalizedDto Category,
    int Units,
    decimal OrderValue,
    decimal SharePercent);

public sealed record ProductSalesReportDto(
    ReportRangeDto Range,
    string SortBy,
    string? CategoryId,
    string? BrandId,
    IReadOnlyList<ProductSalesRowDto> Rows,
    ProductSalesTotals Totals);

public enum ReportCouponState
{
    Live,
    SwitchedOff,
    Expired,
    UsedUp
}

public sealed record CouponUsageRow(
    string Code,
    int Redemptions,
    int CancelledRedemptions,
    decimal DiscountGiven,
    int OrdersCounted,
    decimal OrderValue);

public sealed record CouponReportRowDto(
    string Code,
    string Type,
    decimal Value,
    int Redemptions,
    int CancelledRedemptions,
    decimal DiscountGiven,
    int OrdersCounted,
    decimal AverageOrderValue,
    ReportCouponState State,
    DateTime ExpiryDate,
    int UsageLimit,
    int CurrentUsage);

public sealed record CouponReportDto(
    ReportRangeDto Range,
    IReadOnlyList<CouponReportRowDto> Rows,
    int Redemptions,
    decimal DiscountGiven);

public sealed record StockVariantRow(
    string ProductId,
    LocalizedDto ProductName,
    string Brand,
    LocalizedDto Category,
    string Sku,
    LocalizedDto? Shade,
    string? Size,
    decimal Price,
    int Stock);

public sealed record StockProductRowDto(
    string ProductId,
    LocalizedDto Name,
    string Brand,
    LocalizedDto Category,
    int Variants,
    int Units,
    decimal StockValue,
    int LowStockVariants,
    int OutOfStockVariants);

public sealed record StockTotalsDto(
    int Products,
    int Variants,
    int Units,
    decimal StockValue,
    int LowStockVariants,
    int OutOfStockVariants);

public sealed record StockReportDto(
    string? CategoryId,
    string? BrandId,
    IReadOnlyList<StockProductRowDto> Products,
    IReadOnlyList<StockVariantRow> Variants,
    IReadOnlyList<StockVariantRow> LowStock,
    IReadOnlyList<StockVariantRow> OutOfStock,
    StockTotalsDto Totals);

public sealed record SalesReportRequest(ReportPeriodInput Period, string? GroupBy);

/// <param name="Limit">The most rows to return (the page shows the top 50); null for every matching product.</param>
public sealed record ProductSalesReportRequest(
    ReportPeriodInput Period, string? CategoryId, string? BrandId, string? SortBy, int? Limit);

public sealed record CouponReportRequest(ReportPeriodInput Period);

public sealed record StockReportRequest(string? CategoryId, string? BrandId);

/// <summary>One export: the report's name (see <see cref="ReportKinds"/>) and the same parameters the page takes.</summary>
public sealed record ReportExportRequest(
    string Report,
    ReportPeriodInput Period,
    string? GroupBy,
    string? CategoryId,
    string? BrandId,
    string? SortBy);

/// <summary>
/// Read side of the business reports. Every figure is aggregated by the database; the shop's day boundaries arrive as
/// UTC bounds (and, for grouping by day, as offset segments) computed by the caller.
/// </summary>
public interface IReportReadQueries
{
    /// <summary>
    /// Sales per shop day (only days with orders), over orders placed in the segments. Day boundaries follow each
    /// segment's UTC offset.
    /// </summary>
    Task<IReadOnlyList<DailySalesRow>> GetDailySalesAsync(
        IReadOnlyList<UtcOffsetSegment> segments, CancellationToken cancellationToken = default);

    /// <summary>
    /// Products by what they sold in orders placed in the window that are not cancelled, best first, at most
    /// <paramref name="limit"/> rows (all when null), with the totals of every matching product.
    /// </summary>
    Task<(IReadOnlyList<ProductSalesRow> Rows, ProductSalesTotals Totals)> GetProductSalesAsync(
        DateTime startUtc,
        DateTime endUtcExclusive,
        string? categoryId,
        string? brandId,
        bool byUnits,
        int? limit,
        CancellationToken cancellationToken = default);

    /// <summary>Redemptions made in the window, grouped by coupon, most used first.</summary>
    Task<IReadOnlyList<CouponUsageRow>> GetCouponUsageAsync(
        DateTime startUtc, DateTime endUtcExclusive, CancellationToken cancellationToken = default);

    /// <summary>The coupons with the given codes, for their current terms and use so far.</summary>
    Task<IReadOnlyList<DiscountDto>> GetCouponsAsync(
        IReadOnlyCollection<string> codes, CancellationToken cancellationToken = default);

    /// <summary>Active variants of published products with their stock, optionally within a category and brand.</summary>
    Task<IReadOnlyList<StockVariantRow>> GetStockAsync(
        string? categoryId, string? brandId, CancellationToken cancellationToken = default);

    Task<ReportFilterOptions> GetFilterOptionsAsync(CancellationToken cancellationToken = default);
}
