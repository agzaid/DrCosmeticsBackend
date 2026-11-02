using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Common;
using LumaBeauty.Domain.Customers;

namespace LumaBeauty.Application;

public static class Mapping
{
    public static LocalizedDto ToDto(this LocalizedText text) => new(text.En, text.Ar);

    public static LocalizedDto? ToDtoOrNull(this LocalizedText? text) =>
        text is null ? null : new LocalizedDto(text.En, text.Ar);

    public static LocalizedDto? ToDtoOrNull(this LocalizedDto? text) => text;

    public static ShippingAddressDto ToDto(this ShippingAddress address) => new(
        address.FullName,
        address.MobileNumber,
        address.Governorate,
        address.City,
        address.StreetAddress,
        address.BuildingApt,
        address.DeliveryNotes);

    public static ShippingAddress ToDomain(this ShippingAddressDto address) => ShippingAddress.Create(
        address.FullName,
        address.MobileNumber,
        address.Governorate,
        address.City,
        address.StreetAddress,
        address.BuildingApt,
        address.DeliveryNotes);

    public static AddressDto ToDto(this CustomerAddress address) => new(
        address.Id,
        address.Label,
        address.FullName,
        address.MobileNumber,
        address.Governorate,
        address.City,
        address.StreetAddress,
        address.BuildingApt,
        address.DeliveryNotes,
        address.IsDefault);

    public static AddressInput ToAddressInput(this ShippingAddressDto? address) => new(
        address?.FullName,
        address?.MobileNumber,
        address?.Governorate,
        address?.City,
        address?.StreetAddress,
        address?.BuildingApt,
        address?.DeliveryNotes);
}
