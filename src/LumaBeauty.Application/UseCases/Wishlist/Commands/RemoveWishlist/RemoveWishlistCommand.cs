using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Wishlist.Commands.RemoveWishlist;

public sealed record RemoveWishlistCommand(
    string UserId, string ProductId) : IRequest<Result<Unit>>;

public sealed class RemoveWishlistCommandHandler
    : IRequestHandler<RemoveWishlistCommand, Result<Unit>>
{
    private readonly IWishlistRepository _wishlist;
    private readonly IUnitOfWork _unitOfWork;

    public RemoveWishlistCommandHandler(IWishlistRepository wishlist, IUnitOfWork unitOfWork)
    {
        _wishlist = wishlist;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<Unit>> Handle(
        RemoveWishlistCommand command,
        CancellationToken cancellationToken)
    {
        var userId = command.UserId;
        var productId = command.ProductId;

        await _wishlist.RemoveAsync(userId, productId, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<Unit>.Ok(Unit.Value);
    }
}
