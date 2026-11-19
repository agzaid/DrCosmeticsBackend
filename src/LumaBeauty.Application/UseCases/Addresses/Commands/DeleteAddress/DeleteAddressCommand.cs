using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Addresses.Commands.DeleteAddress;

public sealed record DeleteAddressCommand(
    string UserId, string AddressId) : IRequest<Result<IReadOnlyList<AddressDto>>>;

public sealed class DeleteAddressCommandHandler
    : IRequestHandler<DeleteAddressCommand, Result<IReadOnlyList<AddressDto>>>
{
    private readonly ICustomerAddressRepository _addresses;
    private readonly IUnitOfWork _unitOfWork;

    public DeleteAddressCommandHandler(ICustomerAddressRepository addresses, IUnitOfWork unitOfWork)
    {
        _addresses = addresses;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<IReadOnlyList<AddressDto>>> Handle(
        DeleteAddressCommand command,
        CancellationToken cancellationToken)
    {
        var userId = command.UserId;
        var addressId = command.AddressId;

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
