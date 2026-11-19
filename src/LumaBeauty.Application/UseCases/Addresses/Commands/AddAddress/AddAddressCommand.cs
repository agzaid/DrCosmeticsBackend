using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Domain.Customers;

namespace LumaBeauty.Application.UseCases.Addresses.Commands.AddAddress;

public sealed record AddAddressCommand(
    string UserId, AddressDto Input) : IRequest<Result<IReadOnlyList<AddressDto>>>;

public sealed class AddAddressCommandHandler
    : IRequestHandler<AddAddressCommand, Result<IReadOnlyList<AddressDto>>>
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

    public async Task<Result<IReadOnlyList<AddressDto>>> Handle(
        AddAddressCommand command,
        CancellationToken cancellationToken)
    {
        var userId = command.UserId;
        var input = command.Input;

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
