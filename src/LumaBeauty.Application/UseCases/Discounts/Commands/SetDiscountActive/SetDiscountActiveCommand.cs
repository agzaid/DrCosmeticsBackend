using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Discounts.Commands.CreateDiscount;
using LumaBeauty.Domain.Promotions;

namespace LumaBeauty.Application.UseCases.Discounts.Commands.SetDiscountActive;

public sealed record SetDiscountActiveCommand(string Code, bool Active) : IRequest<Result<DiscountDto>>;

/// <summary>
/// Switches a coupon on or off. Switching off is what "archive" means for coupons (nothing is deleted: orders keep
/// the code they used). Switching on needs the coupon not to have expired.
/// </summary>
public sealed class SetDiscountActiveCommandHandler
    : IRequestHandler<SetDiscountActiveCommand, Result<DiscountDto>>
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

    public async Task<Result<DiscountDto>> Handle(
        SetDiscountActiveCommand command,
        CancellationToken cancellationToken)
    {
        var code = command.Code;
        var active = command.Active;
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
