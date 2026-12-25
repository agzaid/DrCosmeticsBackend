using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Competitors.Common;

namespace LumaBeauty.Application.UseCases.Competitors.Commands.ApplyCompetitorPrice;

public sealed record ApplyCompetitorPriceCommand(string VariantId, decimal Decrease, decimal Increase, string ActorId)
    : IRequest<Result<CompetitorAppliedDto>>;

/// <summary>
/// Sets a variant to what the other shop showed, optionally reduced and increased by fixed EGP amounts. The reading must be
/// in the store's currency and recent; the change is traced on the reading (what was set, when, by whom).
/// </summary>
public sealed class ApplyCompetitorPriceCommandHandler
    : IRequestHandler<ApplyCompetitorPriceCommand, Result<CompetitorAppliedDto>>
{
    private readonly ICompetitorRepository _links;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;

    public ApplyCompetitorPriceCommandHandler(ICompetitorRepository links, IUnitOfWork unitOfWork, IClock clock)
    {
        _links = links;
        _unitOfWork = unitOfWork;
        _clock = clock;
    }

    public async Task<Result<CompetitorAppliedDto>> Handle(
        ApplyCompetitorPriceCommand command,
        CancellationToken cancellationToken)
    {
        var variantId = command.VariantId;
        var decrease = command.Decrease;
        var increase = command.Increase;
        var actorId = command.ActorId;
        if (CompetitorErrors.CheckAdjustments(decrease, increase) is { } invalid)
        {
            return Result<CompetitorAppliedDto>.Fail(invalid);
        }

        if (string.IsNullOrWhiteSpace(variantId))
        {
            return Result<CompetitorAppliedDto>.Fail(CompetitorErrors.VariantNotFound());
        }

        var outcome = await CompetitorPricing.ApplyAsync(
            _links, _unitOfWork, variantId, decrease, increase, actorId, _clock.UtcNow, limitChange: false, cancellationToken);

        return outcome.Applied is { } applied
            ? Result<CompetitorAppliedDto>.Ok(applied)
            : Result<CompetitorAppliedDto>.Fail(outcome.Refusal!);
    }
}
