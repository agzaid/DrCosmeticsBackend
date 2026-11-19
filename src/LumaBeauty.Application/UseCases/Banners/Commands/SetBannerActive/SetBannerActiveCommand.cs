using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Banners.Common;

namespace LumaBeauty.Application.UseCases.Banners.Commands.SetBannerActive;

public sealed record SetBannerActiveCommand(string Id, bool Active) : IRequest<Result<BannerDto>>;

/// <summary>Shows or hides a banner on the storefront without touching anything else.</summary>
public sealed class SetBannerActiveCommandHandler : IRequestHandler<SetBannerActiveCommand, Result<BannerDto>>
{
    private readonly IBannerRepository _banners;
    private readonly IUnitOfWork _unitOfWork;

    public SetBannerActiveCommandHandler(IBannerRepository banners, IUnitOfWork unitOfWork)
    {
        _banners = banners;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<BannerDto>> Handle(
        SetBannerActiveCommand command,
        CancellationToken cancellationToken)
    {
        var id = command.Id;
        var active = command.Active;
        var banner = await _banners.GetForUpdateAsync(id, cancellationToken);
        if (banner is null)
        {
            return Result<BannerDto>.Fail(BannerErrors.NotFound());
        }

        banner.Active = active;
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result<BannerDto>.Ok(BannerRules.ToDto(banner));
    }
}
