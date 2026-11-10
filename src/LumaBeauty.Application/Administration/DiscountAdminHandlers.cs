using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Promotions;

namespace LumaBeauty.Application.Administration;

/// <summary>A coupon with its most recent uses, for the page that edits it.</summary>
public sealed record DiscountDetailsDto(DiscountDto Discount, IReadOnlyList<DiscountRedemptionDto> Redemptions);

public sealed class GetDiscountDetailsQueryHandler
{
    private readonly IDiscountRepository _discounts;
    private readonly IPromotionReadQueries _reads;

    public GetDiscountDetailsQueryHandler(IDiscountRepository discounts, IPromotionReadQueries reads)
    {
        _discounts = discounts;
        _reads = reads;
    }

    public async Task<Result<DiscountDetailsDto>> HandleAsync(
        string code, int recentRedemptions = 20, CancellationToken cancellationToken = default)
    {
        var discount = await _discounts.GetByCodeAsync(DiscountCode.NormalizeCode(code), cancellationToken);
        if (discount is null)
        {
            return Result<DiscountDetailsDto>.Fail(AppError.Of(ErrorCodes.NotFound, "Discount code not found"));
        }

        var redemptions = await _reads.GetRedemptionsAsync(discount.Code, recentRedemptions, cancellationToken);
        return Result<DiscountDetailsDto>.Ok(
            new DiscountDetailsDto(CreateDiscountCommandHandler.ToDto(discount), redemptions));
    }
}

/// <summary>
/// Changes a coupon's terms. The code is its identity and never changes; the number of times it has been used is
/// history and is never edited, but the limit may not be set below it (the database refuses that too).
/// </summary>
public sealed class UpdateDiscountCommandHandler
{
    private readonly IDiscountRepository _discounts;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;

    public UpdateDiscountCommandHandler(IDiscountRepository discounts, IUnitOfWork unitOfWork, IClock clock)
    {
        _discounts = discounts;
        _unitOfWork = unitOfWork;
        _clock = clock;
    }

    public async Task<Result<DiscountDto>> HandleAsync(
        string code, DiscountWriteDto input, CancellationToken cancellationToken = default)
    {
        var discount = await _discounts.GetForUpdateAsync(DiscountCode.NormalizeCode(code), cancellationToken);
        if (discount is null)
        {
            return Result<DiscountDto>.Fail(AppError.Of(ErrorCodes.NotFound, "Discount code not found"));
        }

        var errors = DiscountTerms.Validate(input, _clock.UtcNow, requireFutureExpiry: input.Active);

        if (input.UsageLimit > 0 && input.UsageLimit < discount.CurrentUsage)
        {
            errors["usageLimit"] = new[]
            {
                $"Usage limit cannot be lower than the {discount.CurrentUsage} time(s) the coupon has already been used"
            };
        }

        if (errors.Count > 0)
        {
            return Result<DiscountDto>.Fail(AppError.Validation(errors, "Please correct the highlighted fields"));
        }

        discount.Type = DiscountTerms.NormalizeType(input.Type) == "percentage" ? DiscountType.Percentage : DiscountType.Fixed;
        discount.Value = input.Value;
        discount.MinOrderAmount = input.MinOrderAmount;
        discount.MaxDiscount = input.MaxDiscount;
        discount.ExpiryDateUtc = input.ExpiryDate.ToUniversalTime();
        discount.UsageLimit = input.UsageLimit;
        discount.IsActive = input.Active;

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<DiscountDto>.Ok(CreateDiscountCommandHandler.ToDto(discount));
    }
}

/// <summary>
/// Switches a coupon on or off. Switching off is what "archive" means for coupons (nothing is deleted: orders keep
/// the code they used). Switching on needs the coupon not to have expired.
/// </summary>
public sealed class SetDiscountActiveCommandHandler
{
    private readonly IDiscountRepository _discounts;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;

    public SetDiscountActiveCommandHandler(IDiscountRepository discounts, IUnitOfWork unitOfWork, IClock clock)
    {
        _discounts = discounts;
        _unitOfWork = unitOfWork;
        _clock = clock;
    }

    public async Task<Result<DiscountDto>> HandleAsync(
        string code, bool active, CancellationToken cancellationToken = default)
    {
        var discount = await _discounts.GetForUpdateAsync(DiscountCode.NormalizeCode(code), cancellationToken);
        if (discount is null)
        {
            return Result<DiscountDto>.Fail(AppError.Of(ErrorCodes.NotFound, "Discount code not found"));
        }

        if (active && discount.ExpiryDateUtc <= _clock.UtcNow)
        {
            return Result<DiscountDto>.Fail(AppError.Of(
                ErrorCodes.ValidationFailed,
                $"Coupon {discount.Code} has expired. Edit its expiry date to switch it on again."));
        }

        discount.IsActive = active;
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<DiscountDto>.Ok(CreateDiscountCommandHandler.ToDto(discount));
    }
}
