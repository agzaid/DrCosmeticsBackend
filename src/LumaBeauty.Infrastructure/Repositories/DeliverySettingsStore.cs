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

        return row is null
            ? new DeliverySettingsDto(
                PricingService.DefaultShippingFee,
                PricingService.DefaultFreeShippingThreshold,
                DateTime.MinValue,
                null)
            : Map(row);
    }

    public async Task<DeliverySettingsDto> UpdateAsync(
        decimal deliveryFee,
        decimal freeShippingThreshold,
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

        await _db.SaveChangesAsync(cancellationToken);
        return Map(row);
    }

    private static DeliverySettingsDto Map(StoreSettings row) =>
        new(row.DeliveryFee, row.FreeShippingThreshold, row.UpdatedAtUtc, row.UpdatedBy);
}
