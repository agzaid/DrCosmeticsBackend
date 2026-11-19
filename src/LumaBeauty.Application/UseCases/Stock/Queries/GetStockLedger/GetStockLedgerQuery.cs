using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Stock.Queries.GetStockLedger;

/// <param name="VariantId">Only this variant's entries (the history page).</param>
/// <param name="Search">Matches the SKU, the product name (English or Arabic) or the order number.</param>
/// <param name="FromUtc">Entries at or after this moment.</param>
/// <param name="ToUtc">Entries at or before this moment.</param>
/// <param name="Reason">Matches part of the recorded reason.</param>
public sealed record GetStockLedgerQuery(
    string? VariantId, string? Search, DateTime? FromUtc, DateTime? ToUtc, string? Reason, int Page, int PageSize)
    : IRequest<PagedStockLedgerDto>;

public sealed class GetStockLedgerQueryHandler : IRequestHandler<GetStockLedgerQuery, PagedStockLedgerDto>
{
    public const int MaxPageSize = 100;

    private readonly IStockLedgerReadQueries _reads;

    public GetStockLedgerQueryHandler(IStockLedgerReadQueries reads)
    {
        _reads = reads;
    }

    public Task<PagedStockLedgerDto> Handle(
        GetStockLedgerQuery query,
        CancellationToken cancellationToken)
        => _reads.SearchAsync(
            query with
            {
                VariantId = string.IsNullOrWhiteSpace(query.VariantId) ? null : query.VariantId.Trim(),
                Search = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim(),
                Reason = string.IsNullOrWhiteSpace(query.Reason) ? null : query.Reason.Trim(),
                Page = Paging.ClampPage(query.Page),
                PageSize = Math.Clamp(query.PageSize, 1, MaxPageSize)
            },
            cancellationToken);
}
