using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Customers.Queries.ListCodWatchEntries;

public sealed record ListCodWatchEntriesQuery(string? Search, int Page = 1, int PageSize = 10)
    : IRequest<PagedCodWatchEntriesDto>;

public sealed class ListCodWatchEntriesQueryHandler
    : IRequestHandler<ListCodWatchEntriesQuery, PagedCodWatchEntriesDto>
{
    private readonly ICodWatchlistQueries _reads;

    public ListCodWatchEntriesQueryHandler(ICodWatchlistQueries reads) => _reads = reads;

    public Task<PagedCodWatchEntriesDto> Handle(
        ListCodWatchEntriesQuery query, CancellationToken cancellationToken)
    {
        var search = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim();
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);
        return _reads.ListEntriesAsync(search, page, pageSize, cancellationToken);
    }
}
