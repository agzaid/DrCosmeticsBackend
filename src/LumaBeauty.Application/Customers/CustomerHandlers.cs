using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Customers;

namespace LumaBeauty.Application.Customers;

public sealed class GetAddressesQueryHandler
{
    private readonly ICustomerAddressRepository _addresses;

    public GetAddressesQueryHandler(ICustomerAddressRepository addresses) => _addresses = addresses;

    public async Task<IReadOnlyList<AddressDto>> HandleAsync(
        string userId, CancellationToken cancellationToken = default)
    {
        var list = await _addresses.GetByUserAsync(userId, cancellationToken);
        return list.Select(address => address.ToDto()).ToList();
    }
}

public sealed class AddAddressCommandHandler
{
    private readonly ICustomerAddressRepository _addresses;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;

    public AddAddressCommandHandler(
        ICustomerAddressRepository addresses, IUnitOfWork unitOfWork, IClock clock)
    {
        _addresses = addresses;
        _unitOfWork = unitOfWork;
        _clock = clock;
    }

    public async Task<Result<IReadOnlyList<AddressDto>>> HandleAsync(
        string userId, AddressDto input, CancellationToken cancellationToken = default)
    {
        var errors = AddressValidator.Validate(new AddressInput(
            input.FullName, input.MobileNumber, input.Governorate, input.City, input.StreetAddress,
            input.BuildingApt, input.DeliveryNotes));

        if (errors.Count > 0)
        {
            return Result<IReadOnlyList<AddressDto>>.Fail(
                AppError.Validation(errors, "Please complete all required address information"));
        }

        var isFirst = !await _addresses.AnyAsync(userId, cancellationToken);
        var isDefault = isFirst || input.IsDefault;

        if (isDefault)
        {
            await _addresses.ClearDefaultAsync(userId, cancellationToken);
        }

        await _addresses.AddAsync(new CustomerAddress
        {
            Id = $"addr-{Guid.NewGuid():N}",
            UserId = userId,
            Label = string.IsNullOrWhiteSpace(input.Label) ? null : input.Label.Trim(),
            FullName = input.FullName.Trim(),
            MobileNumber = input.MobileNumber.Trim(),
            Governorate = input.Governorate.Trim(),
            City = input.City.Trim(),
            StreetAddress = input.StreetAddress.Trim(),
            BuildingApt = string.IsNullOrWhiteSpace(input.BuildingApt) ? null : input.BuildingApt.Trim(),
            DeliveryNotes = string.IsNullOrWhiteSpace(input.DeliveryNotes) ? null : input.DeliveryNotes.Trim(),
            IsDefault = isDefault,
            CreatedAtUtc = _clock.UtcNow
        }, cancellationToken);

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var list = await _addresses.GetByUserAsync(userId, cancellationToken);
        return Result<IReadOnlyList<AddressDto>>.Ok(list.Select(address => address.ToDto()).ToList());
    }
}

public sealed class DeleteAddressCommandHandler
{
    private readonly ICustomerAddressRepository _addresses;
    private readonly IUnitOfWork _unitOfWork;

    public DeleteAddressCommandHandler(ICustomerAddressRepository addresses, IUnitOfWork unitOfWork)
    {
        _addresses = addresses;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<IReadOnlyList<AddressDto>>> HandleAsync(
        string userId, string addressId, CancellationToken cancellationToken = default)
    {
        var address = await _addresses.GetAsync(addressId, userId, cancellationToken);
        if (address is null)
        {
            return Result<IReadOnlyList<AddressDto>>.Fail(
                AppError.Of(ErrorCodes.NotFound, "The requested resource was not found."));
        }

        _addresses.Remove(address);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var list = await _addresses.GetByUserAsync(userId, cancellationToken);
        return Result<IReadOnlyList<AddressDto>>.Ok(list.Select(item => item.ToDto()).ToList());
    }
}

public sealed class GetWishlistQueryHandler
{
    private readonly IWishlistRepository _wishlist;

    public GetWishlistQueryHandler(IWishlistRepository wishlist) => _wishlist = wishlist;

    public Task<IReadOnlyList<string>> HandleAsync(string userId, CancellationToken cancellationToken = default) =>
        _wishlist.GetProductIdsAsync(userId, cancellationToken);
}

public sealed class AddWishlistCommandHandler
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

    public async Task<Result<Unit>> HandleAsync(
        string userId, string productId, CancellationToken cancellationToken = default)
    {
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

public sealed class RemoveWishlistCommandHandler
{
    private readonly IWishlistRepository _wishlist;
    private readonly IUnitOfWork _unitOfWork;

    public RemoveWishlistCommandHandler(IWishlistRepository wishlist, IUnitOfWork unitOfWork)
    {
        _wishlist = wishlist;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<Unit>> HandleAsync(
        string userId, string productId, CancellationToken cancellationToken = default)
    {
        await _wishlist.RemoveAsync(userId, productId, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<Unit>.Ok(Unit.Value);
    }
}
