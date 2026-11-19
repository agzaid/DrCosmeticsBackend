using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Discounts.Commands.CreateDiscount;
using LumaBeauty.Application.UseCases.Discounts.Common;
using LumaBeauty.Domain.Promotions;

namespace LumaBeauty.Application.UseCases.Discounts.Commands.UpdateDiscount;

public sealed record UpdateDiscountCommand(string Code, DiscountWriteDto Input) : IRequest<Result<DiscountDto>>;

/// <summary>
/// Changes a coupon's terms. The code is its identity and never changes; the number of times it has been used is
/// history and is never edited, but the limit may not be set below it (the database refuses that too).
/// </summary>
public sealed class UpdateDiscountCommandHandler : IRequestHandler<UpdateDiscountCommand, Result<DiscountDto>>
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

    public async Task<Result<DiscountDto>> Handle(
        UpdateDiscountCommand command,
        CancellationToken cancellationToken)
    {
        var code = command.Code;
        var input = command.Input;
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
