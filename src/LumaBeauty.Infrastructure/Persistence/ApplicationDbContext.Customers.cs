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
    }
}
