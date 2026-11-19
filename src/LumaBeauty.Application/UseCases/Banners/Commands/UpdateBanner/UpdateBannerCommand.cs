using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Banners.Common;

namespace LumaBeauty.Application.UseCases.Banners.Commands.UpdateBanner;

public sealed record UpdateBannerCommand(string Id, BannerWriteDto Input) : IRequest<Result<BannerDto>>;

/// <summary>Changes the content and the active flag of one banner; its place in the order stays.</summary>
public sealed class UpdateBannerCommandHandler : IRequestHandler<UpdateBannerCommand, Result<BannerDto>>
{
    private readonly IBannerRepository _banners;
    private readonly IDiscountRepository _discounts;
    private readonly IProductReadQueries _reads;
    private readonly IUnitOfWork _unitOfWork;

    public UpdateBannerCommandHandler(
        IBannerRepository banners, IDiscountRepository discounts, IProductReadQueries reads, IUnitOfWork unitOfWork)
    {
        _banners = banners;
        _discounts = discounts;
        _reads = reads;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<BannerDto>> Handle(
        UpdateBannerCommand command,
        CancellationToken cancellationToken)
    {
        var id = command.Id;
        var input = command.Input;
        var banner = await _banners.GetForUpdateAsync(id, cancellationToken);
        if (banner is null)
        {
            return Result<BannerDto>.Fail(BannerErrors.NotFound());
        }

        var clean = input.Cleaned();
        var errors = await BannerRules.ValidateContentAsync(clean, _discounts, _reads, cancellationToken);
        if (errors.Count > 0)
        {
            return Result<BannerDto>.Fail(AppError.Validation(errors, "Please correct the highlighted fields"));
        }

        BannerRules.ApplyContent(
            banner, clean.Title, clean.Subtitle, clean.Badge, clean.CtaText,
            clean.CtaCategory, clean.ImageUrl, clean.DiscountCode);
        banner.Active = clean.Active;
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result<BannerDto>.Ok(BannerRules.ToDto(banner));
    }
}
