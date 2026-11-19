using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Competitors.Common;
using LumaBeauty.Domain.Competitors;

namespace LumaBeauty.Application.UseCases.Competitors.Commands.SetCompetitorLink;

public sealed record SetCompetitorLinkCommand(string VariantId, string? Url)
    : IRequest<Result<CompetitorLinkSavedDto>>;

/// <summary>
/// Links a variant to a competitor's product page, moves the link to another address, or removes it (a blank address).
/// A new address starts afresh: what was read from the old one says nothing about it.
/// </summary>
public sealed class SetCompetitorLinkCommandHandler
    : IRequestHandler<SetCompetitorLinkCommand, Result<CompetitorLinkSavedDto>>
{
    private readonly ICompetitorRepository _links;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;

    public SetCompetitorLinkCommandHandler(ICompetitorRepository links, IUnitOfWork unitOfWork, IClock clock)
    {
        _links = links;
        _unitOfWork = unitOfWork;
        _clock = clock;
    }

    public async Task<Result<CompetitorLinkSavedDto>> Handle(
        SetCompetitorLinkCommand command,
        CancellationToken cancellationToken)
    {
        var variantId = command.VariantId;
        var url = command.Url;
        if (string.IsNullOrWhiteSpace(variantId) || !await _links.VariantExistsAsync(variantId, cancellationToken))
        {
            return Result<CompetitorLinkSavedDto>.Fail(CompetitorErrors.VariantNotFound());
        }

        var existing = await _links.GetLinkForUpdateAsync(variantId, cancellationToken);

        if (string.IsNullOrWhiteSpace(url))
        {
            if (existing is not null)
            {
                _links.RemoveLink(existing);
                await _unitOfWork.SaveChangesAsync(cancellationToken);
            }

            return new CompetitorLinkSavedDto(variantId, null, existing is not null);
        }

        if (!CompetitorUrl.TryParse(url, out var uri, out var problem))
        {
            return Result<CompetitorLinkSavedDto>.Fail(
                AppError.Validation(new Dictionary<string, string[]> { ["url"] = new[] { problem } }));
        }

        var address = uri!.AbsoluteUri;
        var now = _clock.UtcNow;

        if (existing is null)
        {
            await _links.AddLinkAsync(
                new CompetitorLink { VariantId = variantId, Url = address, CreatedAtUtc = now, UpdatedAtUtc = now },
                cancellationToken);
        }
        else if (!string.Equals(existing.Url, address, StringComparison.Ordinal))
        {
            existing.Url = address;
            existing.UpdatedAtUtc = now;
            existing.LastCheckedAtUtc = null;
            existing.LastError = null;
            existing.LastPrice = null;
            existing.LastPriceId = null;
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return new CompetitorLinkSavedDto(variantId, address, false);
    }
}
