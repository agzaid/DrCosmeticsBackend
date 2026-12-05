namespace LumaBeauty.Domain.Settings;

/// <summary>
/// A delivery fee that replaces <see cref="StoreSettings.DeliveryFee"/> for orders going to one governorate. A
/// governorate without a row pays the general fee. The free-delivery threshold stays store-wide.
/// </summary>
public sealed class DeliveryZoneFee
{
    /// <summary>The governorate's English name, as an order stores it (Cairo, Giza, ...).</summary>
    public string Governorate { get; set; } = string.Empty;

    public decimal Fee { get; set; }
}
