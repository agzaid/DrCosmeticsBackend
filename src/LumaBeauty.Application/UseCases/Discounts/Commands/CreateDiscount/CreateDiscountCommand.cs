using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Discounts.Common;
using LumaBeauty.Domain.Promotions;

namespace LumaBeauty.Application.UseCases.Discounts.Commands.CreateDiscount;

public sealed record CreateDiscountCommand(DiscountWriteDto Input) : IRequest<Result<DiscountDto>>;

public sealed class CreateDiscountCommandHandler : IRequestHandler<CreateDiscountCommand, Result<DiscountDto>>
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

    public async Task<Result<DiscountDto>> Handle(
        CreateDiscountCommand command,
        CancellationToken cancellationToken)
    {
        var input = command.Input;
        var code = DiscountCode.NormalizeCode(input.Code);
        var errors = DiscountTerms.Validate(input, _clock.UtcNow, requireFutureExpiry: true);

        if (code.Length == 0)
        {
            errors["code"] = new[] { "Code is required" };
        }

        var type = DiscountTerms.NormalizeType(input.Type);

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
