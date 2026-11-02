using LumaBeauty.Domain.Promotions;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.Persistence;

public sealed partial class ApplicationDbContext
{
    private static void ConfigurePromotions(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<DiscountCode>(entity =>
        {
            entity.ToTable("DiscountCodes", table =>
            {
                table.HasCheckConstraint("CK_DiscountCodes_Value", "[Value] > 0");
                table.HasCheckConstraint("CK_DiscountCodes_CurrentUsage", "[CurrentUsage] >= 0");
                table.HasCheckConstraint("CK_DiscountCodes_UsageLimit", "[UsageLimit] >= 0");
                table.HasCheckConstraint(
                    "CK_DiscountCodes_UsageWithinLimit", "[UsageLimit] = 0 OR [CurrentUsage] <= [UsageLimit]");
                table.HasCheckConstraint("CK_DiscountCodes_MinOrderAmount", "[MinOrderAmount] >= 0");
            });

            entity.HasKey(discount => discount.Code);
            // Machine key: binary collation, normalised to upper-case by the application.
            entity.Property(discount => discount.Code)
                .HasMaxLength(64)
                .UseCollation(MachineKeyCollation);
            entity.Property(discount => discount.Type).HasConversion<string>().HasMaxLength(20);
            entity.Property(discount => discount.Value).HasPrecision(18, 2);
            entity.Property(discount => discount.MinOrderAmount).HasPrecision(18, 2);
            entity.Property(discount => discount.MaxDiscount).HasPrecision(18, 2);
            entity.Property(discount => discount.RowVersion).IsRowVersion();
            entity.HasIndex(discount => new { discount.IsActive, discount.ExpiryDateUtc });
        });

        modelBuilder.Entity<DiscountRedemption>(entity =>
        {
            entity.ToTable("DiscountRedemptions");
            entity.HasKey(redemption => redemption.Id);
            entity.Property(redemption => redemption.Id).ValueGeneratedOnAdd();
            entity.Property(redemption => redemption.Code)
                .HasMaxLength(64)
                .UseCollation(MachineKeyCollation)
                .IsRequired();
            entity.Property(redemption => redemption.OrderId).HasMaxLength(64).IsRequired();
            entity.Property(redemption => redemption.Amount).HasPrecision(18, 2);

            entity.HasOne(redemption => redemption.Discount)
                .WithMany(discount => discount.Redemptions)
                .HasForeignKey(redemption => redemption.Code)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasIndex(redemption => new { redemption.Code, redemption.OrderId }).IsUnique();
            entity.HasIndex(redemption => redemption.OrderId);
        });

        modelBuilder.Entity<PromotionalBanner>(entity =>
        {
            entity.ToTable("PromotionalBanners");
            entity.HasKey(banner => banner.Id);
            entity.Property(banner => banner.Id).HasMaxLength(64);
            entity.OwnsOne(banner => banner.Title, owned => OwnLocalized(owned, "Title"));
            entity.OwnsOne(banner => banner.Subtitle, owned => OwnLocalized(owned, "Subtitle", 500));
            entity.OwnsOne(banner => banner.Badge, owned => OwnLocalized(owned, "Badge", 120));
            entity.OwnsOne(banner => banner.CtaText, owned => OwnLocalized(owned, "CtaText", 120));
            entity.Property(banner => banner.CtaCategory).HasMaxLength(64);
            entity.Property(banner => banner.ImageUrl).HasMaxLength(500).IsRequired();
            entity.Property(banner => banner.DiscountCode).HasMaxLength(64);
            entity.Property(banner => banner.SortOrder).HasColumnName("SortOrder");
            entity.HasIndex(banner => new { banner.Active, banner.SortOrder });
        });
    }
}
