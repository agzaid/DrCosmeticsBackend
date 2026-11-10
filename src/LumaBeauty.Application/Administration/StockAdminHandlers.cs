using LumaBeauty.Application.Common;

namespace LumaBeauty.Application.Administration;

/// <summary>One variant as the stock page lists it: the product it belongs to, its stock and its row version.</summary>
/// <param name="Version">The variant's row version (base64), the value a stock-take correction must send back.</param>
public sealed record StockVariantDto(
    string VariantId,
    string ProductId,
    string ProductNameEn,
    string ProductNameAr,
    string? ImageUrl,
    string Sku,
    string? ShadeEn,
    string? ShadeAr,
    string? Size,
    int Stock,
    bool IsActive,
    string Version);

/// <param name="Search">Matches the SKU, the product name (English or Arabic) or the shade.</param>
/// <param name="State">One of <c>all</c>, <c>low</c> (1 to 5), <c>out</c> (0), <c>in</c> (more than 5).</param>
/// <param name="Sort">One of <c>stock</c> (ascending, default), <c>stock-desc</c>, <c>sku</c>, <c>product</c>.</param>
public sealed record StockListRequest(
    string? Search, string? State, bool ActiveOnly, string? Sort, int Page, int PageSize);

public sealed record PagedStockDto(IReadOnlyList<StockVariantDto> Items, int Page, int PageSize, int Total);

/// <summary>The stock level boundaries the stock page and its filters agree on.</summary>
public static class StockLevels
{
    /// <summary>Highest stock still called "low" (the dashboard's low-stock alert uses the same boundary).</summary>
    public const int LowMax = 5;
}

/// <summary>Reads for the stock administration pages.</summary>
public interface IStockListReadQueries
{
    Task<PagedStockDto> SearchAsync(StockListRequest request, CancellationToken cancellationToken = default);

    Task<StockVariantDto?> GetVariantAsync(string variantId, CancellationToken cancellationToken = default);
}

public sealed class GetStockListQueryHandler
{
    public const int MaxPageSize = 100;

    private readonly IStockListReadQueries _reads;

    public GetStockListQueryHandler(IStockListReadQueries reads) => _reads = reads;

    public Task<PagedStockDto> HandleAsync(StockListRequest request, CancellationToken cancellationToken = default) =>
        _reads.SearchAsync(
            request with
            {
                Search = string.IsNullOrWhiteSpace(request.Search) ? null : request.Search.Trim(),
                Page = Paging.ClampPage(request.Page),
                PageSize = Math.Clamp(request.PageSize, 1, MaxPageSize)
            },
            cancellationToken);
}

public sealed class GetStockVariantQueryHandler
{
    private readonly IStockListReadQueries _reads;

    public GetStockVariantQueryHandler(IStockListReadQueries reads) => _reads = reads;

    public async Task<Result<StockVariantDto>> HandleAsync(
        string variantId, CancellationToken cancellationToken = default)
    {
        var variant = string.IsNullOrWhiteSpace(variantId)
            ? null
            : await _reads.GetVariantAsync(variantId, cancellationToken);

        return variant is null
            ? Result<StockVariantDto>.Fail(AppError.Of(ErrorCodes.NotFound, "Variant not found"))
            : Result<StockVariantDto>.Ok(variant);
    }
}
