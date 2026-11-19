using LumaBeauty.Application.UseCases.Stock.Queries.GetStockLedger;

namespace LumaBeauty.Application.Administration;

/// <summary>One row of the stock ledger, with the product, the order and the person resolved for display.</summary>
/// <param name="OrderId">Set when the change came from an order (checkout or a cancellation).</param>
/// <param name="ActorId">Who did it, as recorded: a user id, or <c>guest</c> for a visitor's checkout.</param>
/// <param name="ActorEmail">The e-mail of the user behind <paramref name="ActorId"/>, or null when the id is no user.</param>
/// <param name="ActorName">The name of that user, or null.</param>
public sealed record StockLedgerEntryDto(
    long Id,
    DateTime OccurredAtUtc,
    string ProductId,
    string VariantId,
    string ProductNameEn,
    string ProductNameAr,
    string Sku,
    int Delta,
    int PreviousStock,
    int NewStock,
    string Reason,
    string? OrderId,
    string? OrderNumber,
    string ActorId,
    string? ActorEmail,
    string? ActorName);

/// <param name="NetChange">The sum of the changes of every entry matching the filter (not only this page).</param>
/// <param name="FirstPreviousStock">
/// The stock before the oldest matching entry; with <paramref name="NetChange"/> it reconciles the ledger with the
/// stock: the first previous stock plus the net change is where the variant stands now.
/// </param>
public sealed record PagedStockLedgerDto(
    IReadOnlyList<StockLedgerEntryDto> Items,
    int Page,
    int PageSize,
    int Total,
    int NetChange,
    int? FirstPreviousStock);

public interface IStockLedgerReadQueries
{
    Task<PagedStockLedgerDto> SearchAsync(GetStockLedgerQuery query, CancellationToken cancellationToken = default);
}
