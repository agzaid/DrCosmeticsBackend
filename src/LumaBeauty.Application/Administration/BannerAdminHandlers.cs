using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Promotions;

namespace LumaBeauty.Application.Administration;

/// <summary>What an administrator enters for one homepage banner. The order and the id are the server's business.</summary>
public sealed record BannerWriteDto(
    LocalizedDto Title,
    LocalizedDto Subtitle,
    LocalizedDto Badge,
    LocalizedDto CtaText,
    string? CtaCategory,
    string ImageUrl,
    string? DiscountCode,
    bool Active)
{
    /// <summary>The same content with surrounding blanks removed and a blank optional value turned into none.</summary>
    internal BannerWriteDto Cleaned() => this with
    {
        Title = Clean(Title),
        Subtitle = Clean(Subtitle),
        Badge = Clean(Badge),
        CtaText = Clean(CtaText),
        CtaCategory = string.IsNullOrWhiteSpace(CtaCategory) ? null : CtaCategory.Trim(),
        ImageUrl = (ImageUrl ?? string.Empty).Trim(),
        DiscountCode = string.IsNullOrWhiteSpace(DiscountCode) ? null : DiscountCode.Trim()
    };

    private static LocalizedDto Clean(LocalizedDto? text) =>
        new((text?.En ?? string.Empty).Trim(), (text?.Ar ?? string.Empty).Trim());
}

public enum BannerMoveDirection
{
    Up,
    Down
}

/// <param name="Moved">False when the banner already was first (moving up) or last (moving down) and nothing changed.</param>
public sealed record BannerMoveResult(BannerDto Banner, bool Moved);

internal static class BannerErrors
{
    public static AppError NotFound() => AppError.Of(ErrorCodes.NotFound, "Banner not found");
}

public sealed class GetBannerQueryHandler
{
    private readonly IProductReadQueries _reads;

    public GetBannerQueryHandler(IProductReadQueries reads) => _reads = reads;

    public async Task<Result<BannerDto>> HandleAsync(string id, CancellationToken cancellationToken = default)
    {
        var banner = (await _reads.GetBannersAsync(activeOnly: false, cancellationToken))
            .FirstOrDefault(candidate => string.Equals(candidate.Id, id, StringComparison.Ordinal));

        return banner is null
            ? Result<BannerDto>.Fail(BannerErrors.NotFound())
            : Result<BannerDto>.Ok(banner);
    }
}

/// <summary>Adds a banner at the end of the display order, active or not as entered.</summary>
public sealed class CreateBannerCommandHandler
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

    public async Task<Result<BannerDto>> HandleAsync(
        BannerWriteDto input, CancellationToken cancellationToken = default)
    {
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

/// <summary>Changes the content and the active flag of one banner; its place in the order stays.</summary>
public sealed class UpdateBannerCommandHandler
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

    public async Task<Result<BannerDto>> HandleAsync(
        string id, BannerWriteDto input, CancellationToken cancellationToken = default)
    {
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

/// <summary>Removes a banner for good; the banners after it move up so the order stays 1..N.</summary>
public sealed class DeleteBannerCommandHandler
{
    private readonly IBannerRepository _banners;
    private readonly IUnitOfWork _unitOfWork;

    public DeleteBannerCommandHandler(IBannerRepository banners, IUnitOfWork unitOfWork)
    {
        _banners = banners;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<BannerDto>> HandleAsync(string id, CancellationToken cancellationToken = default)
    {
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

/// <summary>Swaps a banner with its neighbour in the display order (inactive banners take part: they are listed too).</summary>
public sealed class MoveBannerCommandHandler
{
    private readonly IBannerRepository _banners;
    private readonly IUnitOfWork _unitOfWork;

    public MoveBannerCommandHandler(IBannerRepository banners, IUnitOfWork unitOfWork)
    {
        _banners = banners;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<BannerMoveResult>> HandleAsync(
        string id, BannerMoveDirection direction, CancellationToken cancellationToken = default)
    {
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

/// <summary>Shows or hides a banner on the storefront without touching anything else.</summary>
public sealed class SetBannerActiveCommandHandler
{
    private readonly IBannerRepository _banners;
    private readonly IUnitOfWork _unitOfWork;

    public SetBannerActiveCommandHandler(IBannerRepository banners, IUnitOfWork unitOfWork)
    {
        _banners = banners;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<BannerDto>> HandleAsync(
        string id, bool active, CancellationToken cancellationToken = default)
    {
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
