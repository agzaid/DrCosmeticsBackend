using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Discounts.Commands.CreateDiscount;
using LumaBeauty.Domain.Promotions;

namespace LumaBeauty.Application.UseCases.Discounts.Queries.GetDiscountDetails;

public sealed record GetDiscountDetailsQuery(string Code, int RecentRedemptions)
    : IRequest<Result<DiscountDetailsDto>>;

public sealed class GetDiscountDetailsQueryHandler
    : IRequestHandler<GetDiscountDetailsQuery, Result<DiscountDetailsDto>>
{
    private readonly IDiscountRepository _discounts;
    private readonly IPromotionReadQueries _reads;

    public GetDiscountDetailsQueryHandler(IDiscountRepository discounts, IPromotionReadQueries reads)
    {
        _discounts = discounts;
        _reads = reads;
    }

    public async Task<Result<DiscountDetailsDto>> Handle(
        GetDiscountDetailsQuery query,
        CancellationToken cancellationToken)
    {
        var code = query.Code;
        var recentRedemptions = query.RecentRedemptions;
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
