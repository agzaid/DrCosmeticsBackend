using System.Globalization;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Reports.Queries.GetSalesReport;

public sealed record GetSalesReportQuery(ReportPeriodInput Period, string? GroupBy) : IRequest<Result<SalesReportDto>>;

/// <summary>
/// Sales per day, week or month over a date range of the shop's calendar. Orders are counted on the day they were
/// placed; every figure is defined on the report page's footnote and in <see cref="SalesFigures"/>.
/// </summary>
public sealed class GetSalesReportQueryHandler
    : IRequestHandler<GetSalesReportQuery, Result<SalesReportDto>>
{
    private readonly IReportReadQueries _reads;
    private readonly IClock _clock;

    public GetSalesReportQueryHandler(IReportReadQueries reads, IClock clock)
    {
        _reads = reads;
        _clock = clock;
    }

    public async Task<Result<SalesReportDto>> Handle(
        GetSalesReportQuery query,
        CancellationToken cancellationToken)
    {
        var window = ReportRanges.Resolve(query.Period, _clock.UtcNow);
        if (!window.IsSuccess)
        {
            return Result<SalesReportDto>.Fail(window.Error!);
        }

        var grouping = string.IsNullOrWhiteSpace(query.GroupBy) ? ReportGroupings.Day : query.GroupBy.Trim().ToLowerInvariant();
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
