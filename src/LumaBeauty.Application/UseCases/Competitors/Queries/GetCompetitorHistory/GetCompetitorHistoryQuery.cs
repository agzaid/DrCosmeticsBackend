using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Competitors.Common;

namespace LumaBeauty.Application.UseCases.Competitors.Queries.GetCompetitorHistory;

public sealed record GetCompetitorHistoryQuery(string VariantId) : IRequest<Result<CompetitorHistoryDto>>;

public sealed class GetCompetitorHistoryQueryHandler
    : IRequestHandler<GetCompetitorHistoryQuery, Result<CompetitorHistoryDto>>
{
    private readonly ICompetitorReadQueries _reads;

    public GetCompetitorHistoryQueryHandler(ICompetitorReadQueries reads)
    {
        _reads = reads;
    }

    public async Task<Result<CompetitorHistoryDto>> Handle(
        GetCompetitorHistoryQuery query,
        CancellationToken cancellationToken)
    {
        var variantId = query.VariantId;
        var history = string.IsNullOrWhiteSpace(variantId)
            ? null
            : await _reads.GetHistoryAsync(variantId, CompetitorPriceRules.HistorySize, cancellationToken);

        return history is null
            ? Result<CompetitorHistoryDto>.Fail(CompetitorErrors.VariantNotFound())
            : Result<CompetitorHistoryDto>.Ok(history);
    }
}
