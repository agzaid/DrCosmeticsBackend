using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Competitors.Queries.GetCompetitorLinks;

/// <param name="State">One of <c>all</c>, <c>linked</c>, <c>unlinked</c>, <c>cheaper</c> (the other shop is cheaper), <c>dearer</c>, <c>failed</c> (the last check found nothing).</param>
/// <param name="Sort">One of <c>product</c> (default), <c>gap</c> (where we are dearest first), <c>checked</c> (longest unchecked first).</param>
public sealed record GetCompetitorLinksQuery(
    string? Search, string? State, string? Sort, int Page, int PageSize) : IRequest<PagedCompetitorsDto>;

public sealed class GetCompetitorLinksQueryHandler
    : IRequestHandler<GetCompetitorLinksQuery, PagedCompetitorsDto>
{
    public const int MaxPageSize = 100;

    private readonly ICompetitorReadQueries _reads;

    public GetCompetitorLinksQueryHandler(ICompetitorReadQueries reads)
    {
        _reads = reads;
    }

    public Task<PagedCompetitorsDto> Handle(
        GetCompetitorLinksQuery query,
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
