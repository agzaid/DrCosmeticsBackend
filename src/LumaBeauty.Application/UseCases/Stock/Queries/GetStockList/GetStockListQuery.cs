using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Stock.Queries.GetStockList;

/// <param name="Search">Matches the SKU, the product name (English or Arabic) or the shade.</param>
/// <param name="State">One of <c>all</c>, <c>low</c> (1 to 5), <c>out</c> (0), <c>in</c> (more than 5).</param>
/// <param name="Sort">One of <c>stock</c> (ascending, default), <c>stock-desc</c>, <c>sku</c>, <c>product</c>.</param>
public sealed record GetStockListQuery(
    string? Search, string? State, bool ActiveOnly, string? Sort, int Page, int PageSize) : IRequest<PagedStockDto>;

public sealed class GetStockListQueryHandler : IRequestHandler<GetStockListQuery, PagedStockDto>
{
    public const int MaxPageSize = 100;

    private readonly IStockListReadQueries _reads;

    public GetStockListQueryHandler(IStockListReadQueries reads)
    {
        _reads = reads;
    }

    public Task<PagedStockDto> Handle(
        GetStockListQuery query,
        CancellationToken cancellationToken)
        => _reads.SearchAsync(
            query with
            {
                Search = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim(),
                Page = Paging.ClampPage(query.Page),
                PageSize = Math.Clamp(query.PageSize, 1, MaxPageSize)
            },
            cancellationToken);
}
