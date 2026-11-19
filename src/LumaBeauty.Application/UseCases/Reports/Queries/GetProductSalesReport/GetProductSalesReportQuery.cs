using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Reports.Common;

namespace LumaBeauty.Application.UseCases.Reports.Queries.GetProductSalesReport;

/// <param name="Limit">The most rows to return (the page shows the top 50); null for every matching product.</param>
public sealed record GetProductSalesReportQuery(
    ReportPeriodInput Period, string? CategoryId, string? BrandId, string? SortBy, int? Limit)
    : IRequest<Result<ProductSalesReportDto>>;

/// <summary>Top products by units or by order value over a date range, optionally within a category and brand.</summary>
public sealed class GetProductSalesReportQueryHandler
    : IRequestHandler<GetProductSalesReportQuery, Result<ProductSalesReportDto>>
{
    private readonly IReportReadQueries _reads;
    private readonly IClock _clock;

    public GetProductSalesReportQueryHandler(IReportReadQueries reads, IClock clock)
    {
        _reads = reads;
        _clock = clock;
    }

    public async Task<Result<ProductSalesReportDto>> Handle(
        GetProductSalesReportQuery query,
        CancellationToken cancellationToken)
    {
        var window = ReportRanges.Resolve(query.Period, _clock.UtcNow);
        if (!window.IsSuccess)
        {
            return Result<ProductSalesReportDto>.Fail(window.Error!);
        }

        var filterError = await ReportFilters.ValidateAsync<ProductSalesReportDto>(
            _reads, query.CategoryId, query.BrandId, cancellationToken);
        if (filterError is not null)
        {
            return filterError;
        }

        var categoryId = ReportFilters.Clean(query.CategoryId);
        var brandId = ReportFilters.Clean(query.BrandId);
        var sortBy = string.Equals(query.SortBy, ReportSorts.Units, StringComparison.OrdinalIgnoreCase)
            ? ReportSorts.Units
            : ReportSorts.Value;

        var range = window.Value!;
        var (rows, totals) = await _reads.GetProductSalesAsync(
            range.StartUtc, range.EndUtcExclusive, categoryId, brandId, sortBy == ReportSorts.Units, query.Limit, cancellationToken);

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
