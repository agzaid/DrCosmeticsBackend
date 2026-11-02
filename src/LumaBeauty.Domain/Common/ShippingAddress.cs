namespace LumaBeauty.Domain.Common;

/// <summary>
/// Delivery address value object. Copied onto an order at placement so later edits to a saved
/// customer address never rewrite history.
/// </summary>
public sealed class ShippingAddress : IEquatable<ShippingAddress>
{
    public string FullName { get; private set; } = string.Empty;
    public string MobileNumber { get; private set; } = string.Empty;
    public string Governorate { get; private set; } = string.Empty;
    public string City { get; private set; } = string.Empty;
    public string StreetAddress { get; private set; } = string.Empty;
    public string? BuildingApt { get; private set; }
    public string? DeliveryNotes { get; private set; }

    private ShippingAddress()
    {
    }

    private ShippingAddress(
        string fullName,
        string mobileNumber,
        string governorate,
        string city,
        string streetAddress,
        string? buildingApt,
        string? deliveryNotes)
    {
        FullName = fullName;
        MobileNumber = mobileNumber;
        Governorate = governorate;
        City = city;
        StreetAddress = streetAddress;
        BuildingApt = buildingApt;
        DeliveryNotes = deliveryNotes;
    }

    public static ShippingAddress Create(
        string fullName,
        string mobileNumber,
        string governorate,
        string city,
        string streetAddress,
        string? buildingApt = null,
        string? deliveryNotes = null) =>
        new(
            (fullName ?? string.Empty).Trim(),
            (mobileNumber ?? string.Empty).Trim(),
            (governorate ?? string.Empty).Trim(),
            (city ?? string.Empty).Trim(),
            (streetAddress ?? string.Empty).Trim(),
            string.IsNullOrWhiteSpace(buildingApt) ? null : buildingApt.Trim(),
            string.IsNullOrWhiteSpace(deliveryNotes) ? null : deliveryNotes.Trim());

    public static ShippingAddress Empty { get; } = new();

    public bool Equals(ShippingAddress? other) =>
        other is not null
        && FullName == other.FullName
        && MobileNumber == other.MobileNumber
        && Governorate == other.Governorate
        && City == other.City
        && StreetAddress == other.StreetAddress
        && BuildingApt == other.BuildingApt
        && DeliveryNotes == other.DeliveryNotes;

    public override bool Equals(object? obj) => Equals(obj as ShippingAddress);

    public override int GetHashCode() => HashCode.Combine(
        FullName, MobileNumber, Governorate, City, StreetAddress, BuildingApt, DeliveryNotes);
}
