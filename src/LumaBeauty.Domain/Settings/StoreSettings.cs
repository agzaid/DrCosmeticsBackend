namespace LumaBeauty.Domain.Settings;

/// <summary>
/// The one row of store-wide settings an administrator can change while the store is running. Only delivery
/// pricing lives here: it is read by every quote and order, so it cannot be a startup-only configuration value.
/// </summary>
public sealed class StoreSettings
{
    /// <summary>The table always holds exactly this row; the database check constraint enforces it.</summary>
    public const int SingletonId = 1;

    public int Id { get; set; } = SingletonId;

    /// <summary>Charged on an order whose subtotal is below <see cref="FreeShippingThreshold"/>.</summary>
    public decimal DeliveryFee { get; set; } = 50m;

    /// <summary>A subtotal at or above this amount pays no delivery fee. Zero makes every non-empty order free.</summary>
    public decimal FreeShippingThreshold { get; set; } = 600m;

    public DateTime UpdatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }
}
