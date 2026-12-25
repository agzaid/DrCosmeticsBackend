using LumaBeauty.Domain.Customers;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.Persistence;

public sealed partial class ApplicationDbContext
{
    private static void ConfigureCustomers(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CustomerAddress>(entity =>
        {
            entity.ToTable("CustomerAddresses");
            entity.HasKey(address => address.Id);
            entity.Property(address => address.Id).HasMaxLength(64);
            entity.Property(address => address.UserId).HasMaxLength(450).IsRequired();
            entity.Property(address => address.Label).HasMaxLength(64);
            entity.Property(address => address.FullName).HasMaxLength(200).IsRequired();
            entity.Property(address => address.MobileNumber).HasMaxLength(32).IsRequired();
            entity.Property(address => address.Governorate).HasMaxLength(120).IsRequired();
            entity.Property(address => address.City).HasMaxLength(120).IsRequired();
            entity.Property(address => address.StreetAddress).HasMaxLength(400).IsRequired();
            entity.Property(address => address.BuildingApt).HasMaxLength(200);
            entity.Property(address => address.DeliveryNotes).HasMaxLength(500);
            entity.HasIndex(address => address.UserId);
        });

        modelBuilder.Entity<WishlistItem>(entity =>
        {
            entity.ToTable("WishlistItems");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Id).ValueGeneratedOnAdd();
            entity.Property(item => item.UserId).HasMaxLength(450).IsRequired();
            entity.Property(item => item.ProductId).HasMaxLength(64).IsRequired();

            entity.HasOne<Domain.Catalog.Product>()
                .WithMany()
                .HasForeignKey(item => item.ProductId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasIndex(item => new { item.UserId, item.ProductId }).IsUnique();
        });

        modelBuilder.Entity<CodWatchEntry>(entity =>
        {
            entity.ToTable("CodWatchEntries", table =>
            {
                table.HasCheckConstraint(
                    "CK_CodWatchEntries_Identifier",
                    "[CustomerId] IS NOT NULL OR [NormalizedPhone] IS NOT NULL");
                table.HasCheckConstraint(
                    "CK_CodWatchEntries_Reason",
                    "[Reason] IN ('FakeOrder', 'RefusedDelivery', 'NotReceived', 'Other')");
            });

            entity.HasKey(entry => entry.Id);
            entity.Property(entry => entry.Id).HasMaxLength(64);
            entity.Property(entry => entry.CustomerId).HasMaxLength(450);
            entity.Property(entry => entry.CustomerEmail).HasMaxLength(256);
            entity.Property(entry => entry.CustomerName).HasMaxLength(200);
            entity.Property(entry => entry.Phone).HasMaxLength(32);
            entity.Property(entry => entry.NormalizedPhone).HasMaxLength(32).UseCollation(MachineKeyCollation);
            entity.Property(entry => entry.Reason).HasConversion<string>().HasMaxLength(20);
            entity.Property(entry => entry.Note).HasMaxLength(500);
            entity.Property(entry => entry.SourceOrderId).HasMaxLength(64);
            entity.Property(entry => entry.SourceOrderNumber).HasMaxLength(32);
            entity.Property(entry => entry.CreatedBy).HasMaxLength(450);
            entity.Property(entry => entry.UpdatedBy).HasMaxLength(450);

            // One entry per phone number; account-only entries have no normalized phone and are allowed to repeat that
            // null value. The account index is not unique: an account flagged through two phone numbers has two rows.
            entity.HasIndex(entry => entry.NormalizedPhone)
                .IsUnique()
                .HasFilter("[NormalizedPhone] IS NOT NULL");
            entity.HasIndex(entry => entry.CustomerId)
                .HasFilter("[CustomerId] IS NOT NULL");
            entity.HasIndex(entry => entry.CreatedAtUtc);
        });

        modelBuilder.Entity<CodWatchAlert>(entity =>
        {
            entity.ToTable("CodWatchAlerts", table =>
            {
                table.HasCheckConstraint(
                    "CK_CodWatchAlerts_MatchedBy",
                    "[MatchedBy] IN ('account', 'phone', 'both')");
                table.HasCheckConstraint(
                    "CK_CodWatchAlerts_Reason",
                    "[Reason] IN ('FakeOrder', 'RefusedDelivery', 'NotReceived', 'Other')");
            });

            entity.HasKey(alert => alert.Id);
            entity.Property(alert => alert.Id).ValueGeneratedOnAdd();
            entity.Property(alert => alert.OrderId).HasMaxLength(64).IsRequired();
            entity.Property(alert => alert.OrderNumber).HasMaxLength(32).IsRequired();
            entity.Property(alert => alert.WatchEntryId).HasMaxLength(64).IsRequired();
            entity.Property(alert => alert.CustomerId).HasMaxLength(450);
            entity.Property(alert => alert.CustomerEmail).HasMaxLength(256);
            entity.Property(alert => alert.CustomerName).HasMaxLength(200);
            entity.Property(alert => alert.Phone).HasMaxLength(32).IsRequired();
            entity.Property(alert => alert.MatchedBy).HasMaxLength(16).IsRequired();
            entity.Property(alert => alert.Reason).HasConversion<string>().HasMaxLength(20);
            entity.Property(alert => alert.Total).HasPrecision(18, 2);
            entity.Property(alert => alert.ReadBy).HasMaxLength(450);

            // One alert per order, so a retried placement or a second matching identifier cannot double-notify.
            entity.HasIndex(alert => alert.OrderId).IsUnique();
            entity.HasIndex(alert => alert.WatchEntryId);
            entity.HasIndex(alert => new { alert.ReadAtUtc, alert.CreatedAtUtc });
        });
    }
}
