using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Discounts.Queries.GetDiscounts;

public sealed record GetDiscountsQuery : IRequest<IReadOnlyList<DiscountDto>>;

public sealed class GetDiscountsQueryHandler : IRequestHandler<GetDiscountsQuery, IReadOnlyList<DiscountDto>>
{
    private readonly IPromotionReadQueries _reads;

    public GetDiscountsQueryHandler(IPromotionReadQueries reads)
    {
        _reads = reads;
    }

    public Task<IReadOnlyList<DiscountDto>> Handle(
        GetDiscountsQuery query,
        CancellationToken cancellationToken)
        => _reads.GetDiscountsAsync(cancellationToken);
}
