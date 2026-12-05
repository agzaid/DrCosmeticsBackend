using LumaBeauty.Domain.Settings;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.Persistence;

public sealed partial class ApplicationDbContext
{
    private static void ConfigureSettings(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<StoreSettings>(entity =>
        {
            entity.ToTable("StoreSettings", table =>
            {
                table.HasCheckConstraint("CK_StoreSettings_Singleton", "[Id] = 1");
                table.HasCheckConstraint("CK_StoreSettings_DeliveryFee", "[DeliveryFee] >= 0");
                table.HasCheckConstraint("CK_StoreSettings_FreeShippingThreshold", "[FreeShippingThreshold] >= 0");
            });

            entity.HasKey(settings => settings.Id);
            entity.Property(settings => settings.Id).ValueGeneratedNever();
            entity.Property(settings => settings.DeliveryFee).HasPrecision(18, 2);
            entity.Property(settings => settings.FreeShippingThreshold).HasPrecision(18, 2);
            entity.Property(settings => settings.UpdatedBy).HasMaxLength(450);
        });

        modelBuilder.Entity<DeliveryZoneFee>(entity =>
        {
            entity.ToTable("DeliveryZoneFees", table =>
                table.HasCheckConstraint("CK_DeliveryZoneFees_Fee", "[Fee] >= 0"));

            entity.HasKey(zone => zone.Governorate);
            entity.Property(zone => zone.Governorate).HasMaxLength(120).ValueGeneratedNever();
            entity.Property(zone => zone.Fee).HasPrecision(18, 2);
        });
    }
}
