using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Addresses.Queries.GetAddresses;

public sealed record GetAddressesQuery(string UserId) : IRequest<IReadOnlyList<AddressDto>>;

public sealed class GetAddressesQueryHandler
    : IRequestHandler<GetAddressesQuery, IReadOnlyList<AddressDto>>
{
    private readonly ICustomerAddressRepository _addresses;

    public GetAddressesQueryHandler(ICustomerAddressRepository addresses)
    {
        _addresses = addresses;
    }

    public async Task<IReadOnlyList<AddressDto>> Handle(
        GetAddressesQuery query,
        CancellationToken cancellationToken)
    {
        var userId = query.UserId;

        var list = await _addresses.GetByUserAsync(userId, cancellationToken);
        return list.Select(address => address.ToDto()).ToList();
    }
}
