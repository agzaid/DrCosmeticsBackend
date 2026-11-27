using LumaBeauty.Domain.Catalog;
using LumaBeauty.Domain.Competitors;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.Persistence;

public sealed partial class ApplicationDbContext
{
    private static void ConfigureCompetitors(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CompetitorPrice>(entity =>
        {
            entity.ToTable("CompetitorPrices", table =>
            {
                table.HasCheckConstraint("CK_CompetitorPrices_Price", "[Price] > 0");
                table.HasCheckConstraint("CK_CompetitorPrices_Currency", "[Currency] IS NULL OR LEN([Currency]) = 3");
                table.HasCheckConstraint(
                    "CK_CompetitorPrices_Applied",
                    "([AppliedPrice] IS NULL AND [AppliedAtUtc] IS NULL AND [AppliedBy] IS NULL) "
                    + "OR ([AppliedPrice] > 0 AND [AppliedAtUtc] IS NOT NULL AND [AppliedBy] IS NOT NULL)");
            });

            entity.HasKey(price => price.Id);
            entity.Property(price => price.Id).ValueGeneratedOnAdd();
            entity.Property(price => price.VariantId).HasMaxLength(64).IsRequired();
            entity.Property(price => price.Url).HasMaxLength(2000).IsRequired();
            entity.Property(price => price.Price).HasPrecision(18, 2);
            entity.Property(price => price.Currency).HasMaxLength(3);
            entity.Property(price => price.Strategy).HasMaxLength(20).IsRequired();
            entity.Property(price => price.Engine).HasMaxLength(20).IsRequired();
            entity.Property(price => price.PageTitle).HasMaxLength(200);
            entity.Property(price => price.AppliedPrice).HasPrecision(18, 2);
            entity.Property(price => price.AppliedBy).HasMaxLength(450);

            // A variant that goes takes its readings with it.
            entity.HasOne<ProductVariant>()
                .WithMany()
                .HasForeignKey(price => price.VariantId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(price => new { price.VariantId, price.ReadAtUtc });
        });

        modelBuilder.Entity<CompetitorLink>(entity =>
        {
            entity.ToTable("CompetitorLinks", table =>
                table.HasCheckConstraint("CK_CompetitorLinks_Url", "LEN([Url]) > 0"));

            entity.HasKey(link => link.VariantId);
            entity.Property(link => link.VariantId).HasMaxLength(64);
            entity.Property(link => link.Url).HasMaxLength(2000).IsRequired();
            entity.Property(link => link.LastError).HasMaxLength(300);

            entity.HasOne<ProductVariant>()
                .WithOne()
                .HasForeignKey<CompetitorLink>(link => link.VariantId)
                .OnDelete(DeleteBehavior.Cascade);

            // The variant's deletion removes the link and its readings in one statement; this reference must not add
            // a second cascade path, so it only restricts (SQL Server checks it after both rows are gone).
            entity.HasOne(link => link.LastPrice)
                .WithMany()
                .HasForeignKey(link => link.LastPriceId)
                .OnDelete(DeleteBehavior.NoAction);

            entity.HasIndex(link => link.LastPriceId);
        });

        modelBuilder.Entity<ScraperSchedule>(entity =>
        {
            entity.ToTable("ScraperSchedules", table =>
            {
                table.HasCheckConstraint("CK_ScraperSchedules_Singleton", "[Id] = 1");
                table.HasCheckConstraint("CK_ScraperSchedules_TimeOfDay", "[TimeOfDayMinutes] BETWEEN 0 AND 1439");
                table.HasCheckConstraint(
                    "CK_ScraperSchedules_Run",
                    "[LastRunFound] >= 0 AND [LastRunFound] <= [LastRunDone] AND [LastRunDone] <= [LastRunTotal]");
            });

            entity.HasKey(schedule => schedule.Id);
            entity.Property(schedule => schedule.Id).ValueGeneratedNever();
            entity.Property(schedule => schedule.UpdatedBy).HasMaxLength(450);
        });
    }
}
