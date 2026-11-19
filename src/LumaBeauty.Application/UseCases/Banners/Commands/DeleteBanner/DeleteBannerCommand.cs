using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Banners.Common;

namespace LumaBeauty.Application.UseCases.Banners.Commands.DeleteBanner;

public sealed record DeleteBannerCommand(string Id) : IRequest<Result<BannerDto>>;

/// <summary>Removes a banner for good; the banners after it move up so the order stays 1..N.</summary>
public sealed class DeleteBannerCommandHandler : IRequestHandler<DeleteBannerCommand, Result<BannerDto>>
{
    private readonly IBannerRepository _banners;
    private readonly IUnitOfWork _unitOfWork;

    public DeleteBannerCommandHandler(IBannerRepository banners, IUnitOfWork unitOfWork)
    {
        _banners = banners;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<BannerDto>> Handle(
        DeleteBannerCommand command,
        CancellationToken cancellationToken)
    {
        var id = command.Id;
        var all = await _banners.GetAllAsync(cancellationToken);
        var banner = all.FirstOrDefault(candidate => string.Equals(candidate.Id, id, StringComparison.Ordinal));
        if (banner is null)
        {
            return Result<BannerDto>.Fail(BannerErrors.NotFound());
        }

        var removed = BannerRules.ToDto(banner);
        _banners.Remove(banner);
        BannerRules.Renumber(all.Where(candidate => !ReferenceEquals(candidate, banner)));
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result<BannerDto>.Ok(removed);
    }
}
