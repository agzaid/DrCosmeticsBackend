using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Discounts.Commands.CreateDiscount;
using LumaBeauty.Domain.Promotions;

namespace LumaBeauty.Application.UseCases.Discounts.Commands.ArchiveDiscount;

public sealed record ArchiveDiscountCommand(string Code) : IRequest<Result<DiscountDto>>;

public sealed class ArchiveDiscountCommandHandler : IRequestHandler<ArchiveDiscountCommand, Result<DiscountDto>>
{
    private readonly IDiscountRepository _discounts;
    private readonly IUnitOfWork _unitOfWork;

    public ArchiveDiscountCommandHandler(IDiscountRepository discounts, IUnitOfWork unitOfWork)
    {
        _discounts = discounts;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<DiscountDto>> Handle(
        ArchiveDiscountCommand command,
        CancellationToken cancellationToken)
    {
        var code = command.Code;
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
