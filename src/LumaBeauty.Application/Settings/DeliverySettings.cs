namespace LumaBeauty.Application.Settings;

/// <summary>
/// The delivery figures quoted to shoppers and charged on orders. Read from the store's settings row, never from
/// startup configuration, so an administrator's change applies to the next quote without a restart.
/// </summary>
public sealed record DeliverySettingsDto(
    decimal DeliveryFee,
    decimal FreeShippingThreshold,
    DateTime UpdatedAtUtc,
    string? UpdatedBy);

public interface IDeliverySettingsStore
{
    Task<DeliverySettingsDto> GetAsync(CancellationToken cancellationToken = default);

    /// <summary>Writes the singleton row and answers with the stored values.</summary>
    Task<DeliverySettingsDto> UpdateAsync(
        decimal deliveryFee,
        decimal freeShippingThreshold,
        string updatedBy,
        DateTime nowUtc,
        CancellationToken cancellationToken = default);
}
