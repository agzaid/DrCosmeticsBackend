using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Common;
using LumaBeauty.Domain.Promotions;

namespace LumaBeauty.Application.Administration;

public sealed class GetDiscountsQueryHandler
{
    private readonly IPromotionReadQueries _reads;

    public GetDiscountsQueryHandler(IPromotionReadQueries reads) => _reads = reads;

    public Task<IReadOnlyList<DiscountDto>> HandleAsync(CancellationToken cancellationToken = default) =>
        _reads.GetDiscountsAsync(cancellationToken);
}

public sealed class CreateDiscountCommandHandler
{
    private readonly IDiscountRepository _discounts;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;

    public CreateDiscountCommandHandler(
        IDiscountRepository discounts, IUnitOfWork unitOfWork, IClock clock)
    {
        _discounts = discounts;
        _unitOfWork = unitOfWork;
        _clock = clock;
    }

    public async Task<Result<DiscountDto>> HandleAsync(
        DiscountWriteDto input, CancellationToken cancellationToken = default)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var code = DiscountCode.NormalizeCode(input.Code);

        if (code.Length == 0)
        {
            errors["code"] = new[] { "Code is required" };
        }

        var type = (input.Type ?? string.Empty).Trim().ToLowerInvariant();
        if (type is not ("percentage" or "fixed"))
        {
            errors["type"] = new[] { "Type must be 'percentage' or 'fixed'" };
        }

        if (input.Value <= 0)
        {
            errors["value"] = new[] { "Value must be greater than zero" };
        }

        if (type == "percentage" && input.Value > 100)
        {
            errors["value"] = new[] { "Percentage cannot exceed 100" };
        }

        if (input.MinOrderAmount < 0)
        {
            errors["minOrderAmount"] = new[] { "Minimum order amount cannot be negative" };
        }

        if (input.MaxDiscount is < 0)
        {
            errors["maxDiscount"] = new[] { "Maximum discount cannot be negative" };
        }

        if (input.UsageLimit < 0)
        {
            errors["usageLimit"] = new[] { "Usage limit cannot be negative" };
        }

        if (input.ExpiryDate <= _clock.UtcNow)
        {
            errors["expiryDate"] = new[] { "Expiry date must be in the future" };
        }

        if (errors.Count > 0)
        {
            return Result<DiscountDto>.Fail(AppError.Validation(errors, "Please correct the highlighted fields"));
        }

        if (await _discounts.ExistsAsync(code, cancellationToken))
        {
            return Result<DiscountDto>.Fail(new AppError(
                "DuplicateDiscountCode",
                $"Coupon '{code}' already exists.",
                new Dictionary<string, string[]> { ["code"] = new[] { $"Coupon '{code}' already exists." } }));
        }

        var entity = new DiscountCode
        {
            Code = code,
            Type = type == "percentage" ? DiscountType.Percentage : DiscountType.Fixed,
            Value = input.Value,
            MinOrderAmount = input.MinOrderAmount,
            MaxDiscount = input.MaxDiscount,
            ExpiryDateUtc = input.ExpiryDate.ToUniversalTime(),
            UsageLimit = input.UsageLimit,
            CurrentUsage = 0,
            IsActive = input.Active,
            CreatedAtUtc = _clock.UtcNow
        };

        await _discounts.AddAsync(entity, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result<DiscountDto>.Ok(ToDto(entity));
    }

    internal static DiscountDto ToDto(DiscountCode discount) => new(
        discount.Code,
        discount.Type == DiscountType.Percentage ? "percentage" : "fixed",
        discount.Value,
        discount.MinOrderAmount,
        discount.MaxDiscount,
        discount.ExpiryDateUtc,
        discount.UsageLimit,
        discount.CurrentUsage,
        discount.IsActive);
}

public sealed class ArchiveDiscountCommandHandler
{
    private readonly IDiscountRepository _discounts;
    private readonly IUnitOfWork _unitOfWork;

    public ArchiveDiscountCommandHandler(IDiscountRepository discounts, IUnitOfWork unitOfWork)
    {
        _discounts = discounts;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<DiscountDto>> HandleAsync(
        string code, CancellationToken cancellationToken = default)
    {
        var discount = await _discounts.GetForUpdateAsync(
            DiscountCode.NormalizeCode(code), cancellationToken);

        if (discount is null)
        {
            return Result<DiscountDto>.Fail(AppError.Of(ErrorCodes.NotFound, "Discount code not found"));
        }

        discount.IsActive = false;
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result<DiscountDto>.Ok(CreateDiscountCommandHandler.ToDto(discount));
    }
}

public sealed class SaveBannersCommandHandler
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

    public async Task<Result<IReadOnlyList<BannerDto>>> HandleAsync(
        IReadOnlyList<BannerDto> input, CancellationToken cancellationToken = default)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        for (var index = 0; index < input.Count; index++)
        {
            var code = input[index].DiscountCode;
            if (!string.IsNullOrWhiteSpace(code)
                && !await _discounts.ExistsAsync(DiscountCode.NormalizeCode(code), cancellationToken))
            {
                errors[$"banners[{index}].discountCode"] = new[] { "Discount code does not exist" };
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
            var id = string.IsNullOrWhiteSpace(banner.Id) ? $"banner-{Guid.NewGuid():N}" : banner.Id.Trim();
            kept.Add(id);

            // Each banner needs its own LocalizedText instances before EF starts tracking it: the shared
            // LocalizedText.Empty default cannot be used as the owned value of several properties at once.
            var title = LocalizedText.Create(banner.Title.En, banner.Title.Ar);
            var subtitle = LocalizedText.Create(banner.Subtitle.En, banner.Subtitle.Ar);
            var badge = LocalizedText.Create(banner.Badge.En, banner.Badge.Ar);
            var ctaText = LocalizedText.Create(banner.CtaText.En, banner.CtaText.Ar);

            if (!existing.TryGetValue(id, out var entity))
            {
                entity = new PromotionalBanner
                {
                    Id = id,
                    Title = title,
                    Subtitle = subtitle,
                    Badge = badge,
                    CtaText = ctaText
                };
                await _banners.AddAsync(entity, cancellationToken);
            }
            else
            {
                entity.Title = title;
                entity.Subtitle = subtitle;
                entity.Badge = badge;
                entity.CtaText = ctaText;
            }

            entity.CtaCategory = string.IsNullOrWhiteSpace(banner.CtaCategory) ? null : banner.CtaCategory.Trim();
            entity.ImageUrl = banner.ImageUrl ?? string.Empty;
            entity.DiscountCode = string.IsNullOrWhiteSpace(banner.DiscountCode)
                ? null
                : DiscountCode.NormalizeCode(banner.DiscountCode);
            entity.Active = banner.Active;
            entity.SortOrder = banner.Order;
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
            .Select(banner => new BannerDto(
                banner.Id,
                banner.Title.ToDto(),
                banner.Subtitle.ToDto(),
                banner.Badge.ToDto(),
                banner.CtaText.ToDto(),
                banner.CtaCategory,
                banner.ImageUrl,
                banner.DiscountCode,
                banner.Active,
                banner.SortOrder))
            .ToList());
    }
}

public sealed class UploadImageCommandHandler
{
    private static readonly HashSet<string> AllowedContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/jpeg", "image/png", "image/webp"
    };

    private readonly IImageStorage _storage;

    public UploadImageCommandHandler(IImageStorage storage) => _storage = storage;

    public async Task<Result<ImageUploadResult>> HandleAsync(
        Stream content, string? contentType, CancellationToken cancellationToken = default)
    {
        if (content is null || string.IsNullOrWhiteSpace(contentType) || !AllowedContentTypes.Contains(contentType))
        {
            return Result<ImageUploadResult>.Fail(AppError.Validation(
                new Dictionary<string, string[]> { ["file"] = new[] { "Upload a JPEG, PNG or WebP image" } },
                "Upload a JPEG, PNG or WebP image"));
        }

        var saved = await _storage.SaveAsync(content, contentType, cancellationToken);
        return saved.IsSuccess
            ? Result<ImageUploadResult>.Ok(new ImageUploadResult(saved.Value!))
            : Result<ImageUploadResult>.Fail(saved.Error!);
    }
}
