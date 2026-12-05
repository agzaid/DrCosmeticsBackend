namespace LumaBeauty.Application.Settings;

/// <summary>One governorate with its own delivery fee.</summary>
public sealed record DeliveryZoneFeeDto(string Governorate, decimal Fee);

/// <summary>
/// The delivery figures quoted to shoppers and charged on orders. Read from the store's settings rows, never from
/// startup configuration, so an administrator's change applies to the next quote without a restart.
/// </summary>
/// <param name="DeliveryFee">The general fee: charged to every governorate that has no fee of its own.</param>
/// <param name="ZoneFees">Governorates that pay a different fee than <paramref name="DeliveryFee"/>.</param>
public sealed record DeliverySettingsDto(
    decimal DeliveryFee,
    decimal FreeShippingThreshold,
    IReadOnlyList<DeliveryZoneFeeDto> ZoneFees,
    DateTime UpdatedAtUtc,
    string? UpdatedBy)
{
    /// <summary>The fee for a delivery to <paramref name="governorate"/> (the general fee when it has none or is unknown).</summary>
    public decimal FeeFor(string? governorate)
    {
        var name = governorate?.Trim();
        if (!string.IsNullOrEmpty(name))
        {
            foreach (var zone in ZoneFees)
            {
                if (string.Equals(zone.Governorate, name, StringComparison.OrdinalIgnoreCase))
                {
                    return zone.Fee;
                }
            }
        }

        return DeliveryFee;
    }
}

public interface IDeliverySettingsStore
{
    Task<DeliverySettingsDto> GetAsync(CancellationToken cancellationToken = default);

    /// <summary>Writes the singleton row and replaces the governorate fees; answers with the stored values.</summary>
    Task<DeliverySettingsDto> UpdateAsync(
        decimal deliveryFee,
        decimal freeShippingThreshold,
        IReadOnlyList<DeliveryZoneFeeDto> zoneFees,
        string updatedBy,
        DateTime nowUtc,
        CancellationToken cancellationToken = default);
}
