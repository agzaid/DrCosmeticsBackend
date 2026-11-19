using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Domain.Promotions;

namespace LumaBeauty.Application.UseCases.Banners.Commands.SaveBanners;

public sealed record SaveBannersCommand(IReadOnlyList<BannerDto> Input)
    : IRequest<Result<IReadOnlyList<BannerDto>>>;

public sealed class SaveBannersCommandHandler
    : IRequestHandler<SaveBannersCommand, Result<IReadOnlyList<BannerDto>>>
{
    private readonly IBannerRepository _banners;
    private readonly IDiscountRepository _discounts;
    private readonly IUnitOfWork _unitOfWork;

    public SaveBannersCommandHandler(
        IBannerRepository banners, IDiscountRepository discounts, IUnitOfWork unitOfWork)
    {
        _banners = banners;
        _discounts = discounts;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<IReadOnlyList<BannerDto>>> Handle(
        SaveBannersCommand command,
        CancellationToken cancellationToken)
    {
        var input = command.Input;
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        for (var index = 0; index < input.Count; index++)
        {
            if (await BannerRules.IsUnknownDiscountCodeAsync(_discounts, input[index].DiscountCode, cancellationToken))
            {
                errors[$"banners[{index}].discountCode"] = new[] { BannerRules.UnknownDiscountCodeMessage };
            }
        }

        if (errors.Count > 0)
        {
            return Result<IReadOnlyList<BannerDto>>.Fail(
                AppError.Validation(errors, "Please correct the highlighted fields"));
        }

        var existing = (await _banners.GetAllAsync(cancellationToken)).ToDictionary(b => b.Id, StringComparer.Ordinal);
        var kept = new HashSet<string>(StringComparer.Ordinal);

        foreach (var banner in input)
        {
            var id = string.IsNullOrWhiteSpace(banner.Id) ? BannerRules.NewId() : banner.Id.Trim();
            kept.Add(id);

            var isNew = !existing.TryGetValue(id, out var entity);
            entity ??= new PromotionalBanner { Id = id };

            BannerRules.ApplyContent(
                entity, banner.Title, banner.Subtitle, banner.Badge, banner.CtaText,
                banner.CtaCategory, banner.ImageUrl, banner.DiscountCode);
            entity.Active = banner.Active;
            entity.SortOrder = banner.Order;

            if (isNew)
            {
                await _banners.AddAsync(entity, cancellationToken);
            }
        }

        foreach (var pair in existing)
        {
            if (!kept.Contains(pair.Key))
            {
                pair.Value.Active = false;
            }
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var all = await _banners.GetAllAsync(cancellationToken);
        return Result<IReadOnlyList<BannerDto>>.Ok(all
            .OrderBy(banner => banner.SortOrder)
            .Select(BannerRules.ToDto)
            .ToList());
    }
}
