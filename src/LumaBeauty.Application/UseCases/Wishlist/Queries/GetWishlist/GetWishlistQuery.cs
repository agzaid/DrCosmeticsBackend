using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Wishlist.Queries.GetWishlist;

public sealed record GetWishlistQuery(string UserId) : IRequest<IReadOnlyList<string>>;

public sealed class GetWishlistQueryHandler
    : IRequestHandler<GetWishlistQuery, IReadOnlyList<string>>
{
    private readonly IWishlistRepository _wishlist;

    public GetWishlistQueryHandler(IWishlistRepository wishlist)
    {
        _wishlist = wishlist;
    }

    public Task<IReadOnlyList<string>> Handle(
        GetWishlistQuery query,
        CancellationToken cancellationToken)
        => _wishlist.GetProductIdsAsync(query.UserId, cancellationToken);
}
