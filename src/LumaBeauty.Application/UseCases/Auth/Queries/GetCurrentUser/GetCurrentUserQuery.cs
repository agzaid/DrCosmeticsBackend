using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Auth.Queries.GetCurrentUser;

public sealed record GetCurrentUserQuery(string UserId) : IRequest<Result<UserDto>>;

public sealed class GetCurrentUserQueryHandler
    : IRequestHandler<GetCurrentUserQuery, Result<UserDto>>
{
    private readonly IAccountService _accounts;
    private readonly ICustomerAddressRepository _addresses;
    private readonly IWishlistRepository _wishlist;

    public GetCurrentUserQueryHandler(
        IAccountService accounts, ICustomerAddressRepository addresses, IWishlistRepository wishlist)
    {
        _accounts = accounts;
        _addresses = addresses;
        _wishlist = wishlist;
    }

    public async Task<Result<UserDto>> Handle(
        GetCurrentUserQuery query,
        CancellationToken cancellationToken)
    {
        var userId = query.UserId;

        var profile = await _accounts.GetProfileAsync(userId, cancellationToken);
        if (profile is null)
        {
            return Result<UserDto>.Fail(AppError.Of(ErrorCodes.NotFound, "User not found"));
        }

        var addresses = await _addresses.GetByUserAsync(userId, cancellationToken);
        var wishlist = await _wishlist.GetProductIdsAsync(userId, cancellationToken);

        return Result<UserDto>.Ok(new UserDto(
            profile.Id,
            profile.Email,
            profile.FullName,
            profile.MobileNumber,
            profile.Role,
            addresses.Select(address => address.ToDto()).ToList(),
            wishlist));
    }
}
