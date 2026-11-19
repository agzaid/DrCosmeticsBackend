using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Banners.Common;

namespace LumaBeauty.Application.UseCases.Banners.Commands.MoveBanner;

public sealed record MoveBannerCommand(string Id, BannerMoveDirection Direction)
    : IRequest<Result<BannerMoveResult>>;

/// <summary>Swaps a banner with its neighbour in the display order (inactive banners take part: they are listed too).</summary>
public sealed class MoveBannerCommandHandler : IRequestHandler<MoveBannerCommand, Result<BannerMoveResult>>
{
    private readonly IBannerRepository _banners;
    private readonly IUnitOfWork _unitOfWork;

    public MoveBannerCommandHandler(IBannerRepository banners, IUnitOfWork unitOfWork)
    {
        _banners = banners;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<BannerMoveResult>> Handle(
        MoveBannerCommand command,
        CancellationToken cancellationToken)
    {
        var id = command.Id;
        var direction = command.Direction;
        var ordered = BannerRules.Renumber(await _banners.GetAllAsync(cancellationToken));
        var index = ordered.FindIndex(candidate => string.Equals(candidate.Id, id, StringComparison.Ordinal));
        if (index < 0)
        {
            return Result<BannerMoveResult>.Fail(BannerErrors.NotFound());
        }

        var neighbour = direction == BannerMoveDirection.Up ? index - 1 : index + 1;
        var moved = neighbour >= 0 && neighbour < ordered.Count;
        if (moved)
        {
            (ordered[index].SortOrder, ordered[neighbour].SortOrder) =
                (ordered[neighbour].SortOrder, ordered[index].SortOrder);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result<BannerMoveResult>.Ok(new BannerMoveResult(BannerRules.ToDto(ordered[index]), moved));
    }
}
