using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Competitors.Queries.GetCompetitorTargets;

public sealed record GetCompetitorTargetsQuery : IRequest<IReadOnlyList<CompetitorTargetDto>>;

/// <summary>Every linked variant, for the page's "check all" loop (one check per request, so progress is visible).</summary>
public sealed class GetCompetitorTargetsQueryHandler
    : IRequestHandler<GetCompetitorTargetsQuery, IReadOnlyList<CompetitorTargetDto>>
{
    private readonly ICompetitorReadQueries _reads;

    public GetCompetitorTargetsQueryHandler(ICompetitorReadQueries reads)
    {
        _reads = reads;
    }

    public Task<IReadOnlyList<CompetitorTargetDto>> Handle(
        GetCompetitorTargetsQuery query,
        CancellationToken cancellationToken)
        => _reads.GetTargetsAsync(CompetitorPriceRules.MaxTargets, cancellationToken);
}
