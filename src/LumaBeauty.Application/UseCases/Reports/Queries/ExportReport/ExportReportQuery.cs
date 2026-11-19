using System.Globalization;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Reports.Common;
using LumaBeauty.Application.UseCases.Reports.Queries.GetCouponReport;
using LumaBeauty.Application.UseCases.Reports.Queries.GetProductSalesReport;
using LumaBeauty.Application.UseCases.Reports.Queries.GetSalesReport;
using LumaBeauty.Application.UseCases.Reports.Queries.GetStockReport;

namespace LumaBeauty.Application.UseCases.Reports.Queries.ExportReport;

/// <summary>One export: the report's name (see <see cref="ReportKinds"/>) and the same parameters the page takes.</summary>
public sealed record ExportReportQuery(
    string Report,
    ReportPeriodInput Period,
    string? GroupBy,
    string? CategoryId,
    string? BrandId,
    string? SortBy) : IRequest<Result<ReportFileDto>>;

/// <summary>
/// Turns a report into a CSV file for a spreadsheet: UTF-8 with a byte-order mark (so Excel reads Arabic names
/// correctly), numbers with a dot and no thousands separators, RFC 4180 quoting, and text cells that a spreadsheet
/// would run as a formula neutralised.
/// </summary>
public sealed class ExportReportQueryHandler
    : IRequestHandler<ExportReportQuery, Result<ReportFileDto>>
{
    private const string ContentType = "text/csv; charset=utf-8";

    private readonly IMediator _mediator;
    private readonly IClock _clock;

    public ExportReportQueryHandler(IMediator mediator, IClock clock)
    {
        _mediator = mediator;
        _clock = clock;
    }

    public async Task<Result<ReportFileDto>> Handle(
        ExportReportQuery query,
        CancellationToken cancellationToken)
    {
        switch (query.Report?.Trim().ToLowerInvariant())
        {
            case ReportKinds.Sales:
            {
                var report = await _mediator.Send(
                    new GetSalesReportQuery(query.Period, query.GroupBy), cancellationToken);
                return report.IsSuccess
                    ? File(ReportKinds.Sales, report.Value!.Range, ReportCsv.Sales(report.Value))
                    : Result<ReportFileDto>.Fail(report.Error!);
            }

            case ReportKinds.Products:
            {
                var report = await _mediator.Send(
                    new GetProductSalesReportQuery(query.Period, query.CategoryId, query.BrandId, query.SortBy, Limit: null),
                    cancellationToken);
                return report.IsSuccess
                    ? File(ReportKinds.Products, report.Value!.Range, ReportCsv.Products(report.Value))
                    : Result<ReportFileDto>.Fail(report.Error!);
            }

            case ReportKinds.Coupons:
            {
                var report = await _mediator.Send(
                    new GetCouponReportQuery(query.Period), cancellationToken);
                return report.IsSuccess
                    ? File(ReportKinds.Coupons, report.Value!.Range, ReportCsv.Coupons(report.Value))
                    : Result<ReportFileDto>.Fail(report.Error!);
            }

            case ReportKinds.Stock:
            {
                var report = await _mediator.Send(
                    new GetStockReportQuery(query.CategoryId, query.BrandId), cancellationToken);
                return report.IsSuccess
                    ? Result<ReportFileDto>.Ok(new ReportFileDto(StockFileName(query.Period.StoreTimeZone), ContentType, ReportCsv.Stock(report.Value!)))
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
