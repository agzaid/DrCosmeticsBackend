using LumaBeauty.Application.UseCases.Stock.Queries.GetStockList;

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
    Task<PagedStockDto> SearchAsync(GetStockListQuery query, CancellationToken cancellationToken = default);

    Task<StockVariantDto?> GetVariantAsync(string variantId, CancellationToken cancellationToken = default);
}
