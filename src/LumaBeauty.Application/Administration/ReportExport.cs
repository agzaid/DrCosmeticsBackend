using System.Globalization;
using System.Text;
using LumaBeauty.Application.Common;

namespace LumaBeauty.Application.Administration;

/// <summary>
/// Turns a report into a CSV file for a spreadsheet: UTF-8 with a byte-order mark (so Excel reads Arabic names
/// correctly), numbers with a dot and no thousands separators, RFC 4180 quoting, and text cells that a spreadsheet
/// would run as a formula neutralised.
/// </summary>
public sealed class ExportReportQueryHandler
{
    private const string ContentType = "text/csv; charset=utf-8";

    private readonly GetSalesReportQueryHandler _sales;
    private readonly GetProductSalesReportQueryHandler _products;
    private readonly GetCouponReportQueryHandler _coupons;
    private readonly GetStockReportQueryHandler _stock;
    private readonly IClock _clock;

    public ExportReportQueryHandler(
        GetSalesReportQueryHandler sales,
        GetProductSalesReportQueryHandler products,
        GetCouponReportQueryHandler coupons,
        GetStockReportQueryHandler stock,
        IClock clock)
    {
        _sales = sales;
        _products = products;
        _coupons = coupons;
        _stock = stock;
        _clock = clock;
    }

    public async Task<Result<ReportFileDto>> HandleAsync(
        ReportExportRequest request, CancellationToken cancellationToken = default)
    {
        switch (request.Report?.Trim().ToLowerInvariant())
        {
            case ReportKinds.Sales:
            {
                var report = await _sales.HandleAsync(new SalesReportRequest(request.Period, request.GroupBy), cancellationToken);
                return report.IsSuccess
                    ? File(ReportKinds.Sales, report.Value!.Range, ReportCsv.Sales(report.Value))
                    : Result<ReportFileDto>.Fail(report.Error!);
            }

            case ReportKinds.Products:
            {
                var report = await _products.HandleAsync(
                    new ProductSalesReportRequest(request.Period, request.CategoryId, request.BrandId, request.SortBy, Limit: null),
                    cancellationToken);
                return report.IsSuccess
                    ? File(ReportKinds.Products, report.Value!.Range, ReportCsv.Products(report.Value))
                    : Result<ReportFileDto>.Fail(report.Error!);
            }

            case ReportKinds.Coupons:
            {
                var report = await _coupons.HandleAsync(new CouponReportRequest(request.Period), cancellationToken);
                return report.IsSuccess
                    ? File(ReportKinds.Coupons, report.Value!.Range, ReportCsv.Coupons(report.Value))
                    : Result<ReportFileDto>.Fail(report.Error!);
            }

            case ReportKinds.Stock:
            {
                var report = await _stock.HandleAsync(new StockReportRequest(request.CategoryId, request.BrandId), cancellationToken);
                return report.IsSuccess
                    ? Result<ReportFileDto>.Ok(new ReportFileDto(StockFileName(request.Period.StoreTimeZone), ContentType, ReportCsv.Stock(report.Value!)))
                    : Result<ReportFileDto>.Fail(report.Error!);
            }

            default:
                return Result<ReportFileDto>.Fail(AppError.Of(ErrorCodes.NotFound, "That report does not exist."));
        }
    }

    /// <summary>Stock is a picture of now, so its file is named for today in the shop's calendar.</summary>
    private string StockFileName(TimeZoneInfo storeTimeZone) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"luma-stock-{new StoreCalendar(storeTimeZone).DateOf(_clock.UtcNow):yyyy-MM-dd}.csv");

    private static Result<ReportFileDto> File(string kind, ReportRangeDto range, byte[] content) =>
        Result<ReportFileDto>.Ok(new ReportFileDto(
            string.Create(CultureInfo.InvariantCulture, $"luma-{kind}-{range.From:yyyy-MM-dd}_to_{range.To:yyyy-MM-dd}.csv"),
            ContentType,
            content));
}

/// <summary>The CSV layout of each report. One header row, then one row per period, product, coupon or variant.</summary>
internal static class ReportCsv
{
    public static byte[] Sales(SalesReportDto report) => Build(
        new[]
        {
            "Period", "Period start", "Period end", "Orders", "Units sold", "Gross sales", "Discounts", "Delivery fees",
            "Order value", "Average order value", "Cancelled orders", "Cancelled value", "Cash collected"
        },
        report.Periods.Select(period => new[]
        {
            Text(period.Label), Text(Iso(period.Start)), Text(Iso(period.End)),
            Number(period.Figures.Orders), Number(period.Figures.Units), Number(period.Figures.GrossSales),
            Number(period.Figures.Discounts), Number(period.Figures.DeliveryFees), Number(period.Figures.OrderValue),
            Number(period.Figures.AverageOrderValue), Number(period.Figures.CancelledOrders),
            Number(period.Figures.CancelledValue), Number(period.Figures.CashCollected)
        }));

    public static byte[] Products(ProductSalesReportDto report) => Build(
        new[] { "Product ID", "Product (English)", "Product (Arabic)", "Brand", "Category", "Units sold", "Order value", "Share of total (%)" },
        report.Rows.Select(row => new[]
        {
            Text(row.ProductId), Text(row.Name.En), Text(row.Name.Ar), Text(row.Brand), Text(row.Category.En),
            Number(row.Units), Number(row.OrderValue), Number(row.SharePercent)
        }));

    public static byte[] Coupons(CouponReportDto report) => Build(
        new[]
        {
            "Code", "Type", "Value", "Redemptions", "Redemptions on cancelled orders", "Discount given",
            "Orders counted", "Average order value", "State", "Used so far", "Usage limit (0 = unlimited)", "Expires (UTC)"
        },
        report.Rows.Select(row => new[]
        {
            Text(row.Code), Text(row.Type), Number(row.Value), Number(row.Redemptions), Number(row.CancelledRedemptions),
            Number(row.DiscountGiven), Number(row.OrdersCounted), Number(row.AverageOrderValue), Text(StateName(row.State)),
            Number(row.CurrentUsage), Number(row.UsageLimit),
            Text(row.ExpiryDate.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))
        }));

    public static byte[] Stock(StockReportDto report) => Build(
        new[]
        {
            "Product ID", "Product (English)", "Product (Arabic)", "Brand", "Category", "SKU", "Shade (English)",
            "Shade (Arabic)", "Size", "Price", "Units in stock", "Stock value at selling price", "Stock level"
        },
        report.Variants.Select(variant => new[]
        {
            Text(variant.ProductId), Text(variant.ProductName.En), Text(variant.ProductName.Ar), Text(variant.Brand),
            Text(variant.Category.En), Text(variant.Sku), Text(variant.Shade?.En), Text(variant.Shade?.Ar), Text(variant.Size),
            Number(variant.Price), Number(variant.Stock), Number(variant.Stock * variant.Price),
            Text(variant.Stock == 0 ? "Out of stock" : variant.Stock <= ReportLimits.LowStockThreshold ? "Low" : "OK")
        }));

    public static string StateName(ReportCouponState state) => state switch
    {
        ReportCouponState.Live => "Live",
        ReportCouponState.SwitchedOff => "Switched off",
        ReportCouponState.Expired => "Expired",
        _ => "Used up"
    };

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private readonly record struct Cell(string Value, bool IsText);

    private static Cell Text(string? value) => new(value ?? string.Empty, true);

    private static Cell Number(decimal value) => new(value.ToString("0.00", CultureInfo.InvariantCulture), false);

    private static Cell Number(int value) => new(value.ToString(CultureInfo.InvariantCulture), false);

    private static byte[] Build(string[] header, IEnumerable<Cell[]> rows)
    {
        var text = new StringBuilder();
        text.Append(string.Join(",", header.Select(name => Encode(new Cell(name, true))))).Append("\r\n");
        foreach (var row in rows)
        {
            text.Append(string.Join(",", row.Select(Encode))).Append("\r\n");
        }

        var body = Encoding.UTF8.GetBytes(text.ToString());
        var preamble = Encoding.UTF8.GetPreamble();
        var bytes = new byte[preamble.Length + body.Length];
        preamble.CopyTo(bytes, 0);
        body.CopyTo(bytes, preamble.Length);
        return bytes;
    }

    /// <summary>
    /// One CSV field. A text cell that begins with a character a spreadsheet reads as the start of a formula gets an
    /// apostrophe in front, so it opens as text; numbers are formatted by us and never need it. Quoting follows
    /// RFC 4180: a field with a comma, a quote or a line break is wrapped in quotes and its quotes are doubled.
    /// </summary>
    private static string Encode(Cell cell)
    {
        var value = cell.Value;
        if (cell.IsText && value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            value = "'" + value;
        }

        return value.AsSpan().IndexOfAny(",\"\r\n") >= 0
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;
    }
}
