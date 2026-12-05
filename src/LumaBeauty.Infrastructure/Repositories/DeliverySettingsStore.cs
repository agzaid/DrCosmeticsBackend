using LumaBeauty.Application.Common;
using LumaBeauty.Application.Settings;
using LumaBeauty.Domain.Settings;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.Repositories;

public sealed class DeliverySettingsStore : IDeliverySettingsStore
{
    private readonly ApplicationDbContext _db;

    public DeliverySettingsStore(ApplicationDbContext db) => _db = db;

    public async Task<DeliverySettingsDto> GetAsync(CancellationToken cancellationToken = default)
    {
        var row = await _db.StoreSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(settings => settings.Id == StoreSettings.SingletonId, cancellationToken);
        var zones = await ReadZonesAsync(cancellationToken);

        return row is null
            ? new DeliverySettingsDto(
                PricingService.DefaultShippingFee,
                PricingService.DefaultFreeShippingThreshold,
                zones,
                DateTime.MinValue,
                null)
            : Map(row, zones);
    }

    public async Task<DeliverySettingsDto> UpdateAsync(
        decimal deliveryFee,
        decimal freeShippingThreshold,
        IReadOnlyList<DeliveryZoneFeeDto> zoneFees,
        string updatedBy,
        DateTime nowUtc,
        CancellationToken cancellationToken = default)
    {
        var row = await _db.StoreSettings
            .FirstOrDefaultAsync(settings => settings.Id == StoreSettings.SingletonId, cancellationToken);

        if (row is null)
        {
            row = new StoreSettings();
            _db.StoreSettings.Add(row);
        }

        row.DeliveryFee = deliveryFee;
        row.FreeShippingThreshold = freeShippingThreshold;
        row.UpdatedAtUtc = nowUtc;
        row.UpdatedBy = updatedBy;

        var existing = await _db.DeliveryZoneFees.ToListAsync(cancellationToken);
        var wanted = zoneFees.ToDictionary(zone => zone.Governorate, StringComparer.OrdinalIgnoreCase);

        foreach (var current in existing)
        {
            if (wanted.TryGetValue(current.Governorate, out var next))
            {
                current.Fee = next.Fee;
            }
            else
            {
                _db.DeliveryZoneFees.Remove(current);
            }
        }

        var kept = existing.Select(current => current.Governorate).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var zone in zoneFees.Where(zone => !kept.Contains(zone.Governorate)))
        {
            _db.DeliveryZoneFees.Add(new DeliveryZoneFee { Governorate = zone.Governorate, Fee = zone.Fee });
        }

        await _db.SaveChangesAsync(cancellationToken);
        return Map(row, await ReadZonesAsync(cancellationToken));
    }

    private async Task<IReadOnlyList<DeliveryZoneFeeDto>> ReadZonesAsync(CancellationToken cancellationToken) =>
        await _db.DeliveryZoneFees
            .AsNoTracking()
            .OrderBy(zone => zone.Governorate)
            .Select(zone => new DeliveryZoneFeeDto(zone.Governorate, zone.Fee))
            .ToListAsync(cancellationToken);

    private static DeliverySettingsDto Map(StoreSettings row, IReadOnlyList<DeliveryZoneFeeDto> zones) =>
        new(row.DeliveryFee, row.FreeShippingThreshold, zones, row.UpdatedAtUtc, row.UpdatedBy);
}
