using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Reports.Common;

namespace LumaBeauty.Application.UseCases.Reports.Queries.GetStockReport;

public sealed record GetStockReportQuery(string? CategoryId, string? BrandId) : IRequest<Result<StockReportDto>>;

/// <summary>
/// What is on the shelves right now, valued at the selling price (the data holds no cost price). Archived products and
/// switched-off variants are not for sale and are left out.
/// </summary>
public sealed class GetStockReportQueryHandler
    : IRequestHandler<GetStockReportQuery, Result<StockReportDto>>
{
    private readonly IReportReadQueries _reads;

    public GetStockReportQueryHandler(IReportReadQueries reads)
    {
        _reads = reads;
    }

    public async Task<Result<StockReportDto>> Handle(
        GetStockReportQuery query,
        CancellationToken cancellationToken)
    {
        var filterError = await ReportFilters.ValidateAsync<StockReportDto>(
            _reads, query.CategoryId, query.BrandId, cancellationToken);
        if (filterError is not null)
        {
            return filterError;
        }

        var categoryId = ReportFilters.Clean(query.CategoryId);
        var brandId = ReportFilters.Clean(query.BrandId);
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
