using LumaBeauty.Application.Common;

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

/// <param name="VariantId">Only this variant's entries (the history page).</param>
/// <param name="Search">Matches the SKU, the product name (English or Arabic) or the order number.</param>
/// <param name="FromUtc">Entries at or after this moment.</param>
/// <param name="ToUtc">Entries at or before this moment.</param>
/// <param name="Reason">Matches part of the recorded reason.</param>
public sealed record StockLedgerRequest(
    string? VariantId, string? Search, DateTime? FromUtc, DateTime? ToUtc, string? Reason, int Page, int PageSize);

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
    Task<PagedStockLedgerDto> SearchAsync(StockLedgerRequest request, CancellationToken cancellationToken = default);
}

public sealed class GetStockLedgerQueryHandler
{
    public const int MaxPageSize = 100;

    private readonly IStockLedgerReadQueries _reads;

    public GetStockLedgerQueryHandler(IStockLedgerReadQueries reads) => _reads = reads;

    public Task<PagedStockLedgerDto> HandleAsync(
        StockLedgerRequest request, CancellationToken cancellationToken = default) =>
        _reads.SearchAsync(
            request with
            {
                VariantId = string.IsNullOrWhiteSpace(request.VariantId) ? null : request.VariantId.Trim(),
                Search = string.IsNullOrWhiteSpace(request.Search) ? null : request.Search.Trim(),
                Reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim(),
                Page = Paging.ClampPage(request.Page),
                PageSize = Math.Clamp(request.PageSize, 1, MaxPageSize)
            },
            cancellationToken);
}
