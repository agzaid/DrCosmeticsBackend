using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Competitors.Common;

namespace LumaBeauty.Application.UseCases.Competitors.Commands.ApplyAllCompetitorPrices;

public sealed record ApplyAllCompetitorPricesCommand(decimal Decrease, decimal Increase, string ActorId)
    : IRequest<Result<CompetitorBulkApplyDto>>;

/// <summary>
/// Applies every fresh, not yet applied reading in the store's currency, optionally reduced and increased by fixed EGP
/// amounts. A variant whose price would move by more than half, or that cannot be applied for another reason, is skipped.
/// </summary>
public sealed class ApplyAllCompetitorPricesCommandHandler
    : IRequestHandler<ApplyAllCompetitorPricesCommand, Result<CompetitorBulkApplyDto>>
{
    private readonly ICompetitorReadQueries _reads;
    private readonly ICompetitorRepository _links;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;

    public ApplyAllCompetitorPricesCommandHandler(
        ICompetitorReadQueries reads, ICompetitorRepository links, IUnitOfWork unitOfWork, IClock clock)
    {
        _reads = reads;
        _links = links;
        _unitOfWork = unitOfWork;
        _clock = clock;
    }

    public async Task<Result<CompetitorBulkApplyDto>> Handle(
        ApplyAllCompetitorPricesCommand command,
        CancellationToken cancellationToken)
    {
        var decrease = command.Decrease;
        var increase = command.Increase;
        var actorId = command.ActorId;
        if (CompetitorErrors.CheckAdjustments(decrease, increase) is { } invalid)
        {
            return Result<CompetitorBulkApplyDto>.Fail(invalid);
        }

        var now = _clock.UtcNow;
        var candidates = await _reads.GetBulkApplyCandidatesAsync(now - CompetitorPriceRules.MaxReadingAge, cancellationToken);

        var applied = 0;
        var unchanged = 0;
        var skipped = new List<CompetitorSkippedDto>();

        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var outcome = await CompetitorPricing.ApplyAsync(
                _links, _unitOfWork, candidate.VariantId, decrease, increase, actorId, now, limitChange: true, cancellationToken);

            // Each variant starts from what the database holds now, whatever happened to the one before.
            _links.ForgetLoaded();

            if (outcome.Applied is { } done)
            {
                if (done.NewPrice == done.PreviousPrice)
                {
                    unchanged++;
                }
                else
                {
                    applied++;
                }
            }
            else
            {
                skipped.Add(new CompetitorSkippedDto(candidate.VariantId, candidate.Label, outcome.Refusal!.Message));
            }
        }

        return new CompetitorBulkApplyDto(applied, unchanged, skipped);
    }
}
