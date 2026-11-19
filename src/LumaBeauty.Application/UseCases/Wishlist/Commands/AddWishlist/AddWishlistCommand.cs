using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Domain.Customers;

namespace LumaBeauty.Application.UseCases.Wishlist.Commands.AddWishlist;

public sealed record AddWishlistCommand(
    string UserId, string ProductId) : IRequest<Result<Unit>>;

public sealed class AddWishlistCommandHandler
    : IRequestHandler<AddWishlistCommand, Result<Unit>>
{
    private readonly IWishlistRepository _wishlist;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;

    public AddWishlistCommandHandler(IWishlistRepository wishlist, IUnitOfWork unitOfWork, IClock clock)
    {
        _wishlist = wishlist;
        _unitOfWork = unitOfWork;
        _clock = clock;
    }

    public async Task<Result<Unit>> Handle(
        AddWishlistCommand command,
        CancellationToken cancellationToken)
    {
        var userId = command.UserId;
        var productId = command.ProductId;

        if (!await _wishlist.ProductExistsAsync(productId, cancellationToken))
        {
            return Result<Unit>.Fail(AppError.Of(ErrorCodes.NotFound, "The requested resource was not found."));
        }

        if (await _wishlist.ExistsAsync(userId, productId, cancellationToken))
        {
            return Result<Unit>.Ok(Unit.Value);
        }

        await _wishlist.AddAsync(new WishlistItem
        {
            UserId = userId,
            ProductId = productId,
            CreatedAtUtc = _clock.UtcNow
        }, cancellationToken);

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<Unit>.Ok(Unit.Value);
    }
}
