namespace LumaBeauty.Application.Administration;

/// <summary>
/// One buyable variant as the order entry page offers it: only active variants of published products appear, because
/// those are the only ones an order can contain.
/// </summary>
/// <param name="ProductName">The English name; the Arabic one when the English one is empty.</param>
/// <param name="Shade">The shade name in English (Arabic when empty), or null for a variant without a shade.</param>
public sealed record OrderEntryVariantDto(
    string VariantId,
    string ProductId,
    string ProductName,
    string Brand,
    string Sku,
    string? Shade,
    string? Size,
    decimal Price,
    int Stock,
    string? Image);

/// <summary>Reads for the order entry page.</summary>
public interface IOrderEntryReadQueries
{
    /// <summary>
    /// Variants whose SKU, product name (English or Arabic), brand or shade contains <paramref name="term"/>, by product
    /// name then SKU, at most <paramref name="limit"/> of them.
    /// </summary>
    Task<IReadOnlyList<OrderEntryVariantDto>> SearchVariantsAsync(
        string term, int limit, CancellationToken cancellationToken = default);
}
