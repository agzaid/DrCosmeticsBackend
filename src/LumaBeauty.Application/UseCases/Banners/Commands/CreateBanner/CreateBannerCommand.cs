using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Domain.Promotions;

namespace LumaBeauty.Application.UseCases.Banners.Commands.CreateBanner;

public sealed record CreateBannerCommand(BannerWriteDto Input) : IRequest<Result<BannerDto>>;

/// <summary>Adds a banner at the end of the display order, active or not as entered.</summary>
public sealed class CreateBannerCommandHandler : IRequestHandler<CreateBannerCommand, Result<BannerDto>>
{
    private readonly IBannerRepository _banners;
    private readonly IDiscountRepository _discounts;
    private readonly IProductReadQueries _reads;
    private readonly IUnitOfWork _unitOfWork;

    public CreateBannerCommandHandler(
        IBannerRepository banners, IDiscountRepository discounts, IProductReadQueries reads, IUnitOfWork unitOfWork)
    {
        _banners = banners;
        _discounts = discounts;
        _reads = reads;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<BannerDto>> Handle(
        CreateBannerCommand command,
        CancellationToken cancellationToken)
    {
        var input = command.Input;
        var clean = input.Cleaned();
        var errors = await BannerRules.ValidateContentAsync(clean, _discounts, _reads, cancellationToken);
        if (errors.Count > 0)
        {
            return Result<BannerDto>.Fail(AppError.Validation(errors, "Please correct the highlighted fields"));
        }

        var ordered = BannerRules.Renumber(await _banners.GetAllAsync(cancellationToken));

        var banner = new PromotionalBanner { Id = BannerRules.NewId() };
        BannerRules.ApplyContent(
            banner, clean.Title, clean.Subtitle, clean.Badge, clean.CtaText,
            clean.CtaCategory, clean.ImageUrl, clean.DiscountCode);
        banner.Active = clean.Active;
        banner.SortOrder = ordered.Count + 1;

        await _banners.AddAsync(banner, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result<BannerDto>.Ok(BannerRules.ToDto(banner));
    }
}
