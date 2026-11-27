using LumaBeauty.Domain.Catalog;
using LumaBeauty.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.Persistence;

public sealed partial class ApplicationDbContext
{
    private static void ConfigureOrders(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Order>(entity =>
        {
            entity.ToTable("Orders", table =>
            {
                table.HasCheckConstraint("CK_Orders_Subtotal", "[Subtotal] >= 0");
                table.HasCheckConstraint("CK_Orders_DiscountAmount", "[DiscountAmount] >= 0");
                table.HasCheckConstraint("CK_Orders_DeliveryFee", "[DeliveryFee] >= 0");
                table.HasCheckConstraint("CK_Orders_Total", "[Total] >= 0");

                // Unsafe direct writes must fail in the database, not only in application code.
                table.HasCheckConstraint(
                    "CK_Orders_Status",
                    "[Status] IN ('Pending','Confirmed','Shipped','OutForDelivery','Delivered','Cancelled')");
                table.HasCheckConstraint("CK_Orders_PaymentStatus", "[PaymentStatus] IN ('Unpaid','Collected')");
                table.HasCheckConstraint("CK_Orders_Origin", "[Origin] IN ('Customer','Guest','LegacyImport','Admin')");
                table.HasCheckConstraint("CK_Orders_DiscountWithinSubtotal", "[DiscountAmount] <= [Subtotal]");
                table.HasCheckConstraint(
                    "CK_Orders_TotalArithmetic", "[Total] = [Subtotal] - [DiscountAmount] + [DeliveryFee]");
                table.HasCheckConstraint(
                    "CK_Orders_PaymentCollection",
                    "([PaymentStatus] = 'Collected' AND [PaymentCollectedAmount] IS NOT NULL "
                    + "AND [PaymentCollectedAtUtc] IS NOT NULL AND [PaymentCollectedBy] IS NOT NULL "
                    + "AND [PaymentCollectedAmount] = [Total]) "
                    + "OR ([PaymentStatus] = 'Unpaid' AND [PaymentCollectedAmount] IS NULL "
                    + "AND [PaymentCollectedAtUtc] IS NULL AND [PaymentCollectedBy] IS NULL)");
                table.HasCheckConstraint(
                    "CK_Orders_CancelledIsUncollected", "NOT ([Status] = 'Cancelled' AND [PaymentStatus] = 'Collected')");
                table.HasCheckConstraint(
                    "CK_Orders_StockRestoredOnlyWhenCancelled", "[StockRestored] = 0 OR [Status] = 'Cancelled'");
            });

            entity.HasKey(order => order.Id);
            entity.Property(order => order.Id).HasMaxLength(64);
            entity.Property(order => order.OrderNumber)
                .HasMaxLength(32)
                .UseCollation(MachineKeyCollation)
                .IsRequired();
            entity.HasIndex(order => order.OrderNumber).IsUnique();

            entity.Property(order => order.CustomerId).HasMaxLength(450);
            entity.Property(order => order.CustomerEmail).HasMaxLength(256);
            entity.Property(order => order.GuestSessionId).HasMaxLength(64);
            entity.Property(order => order.Origin).HasConversion<string>().HasMaxLength(20);

            entity.OwnsOne(order => order.ShippingAddress, owned =>
            {
                owned.Property(address => address.FullName)
                    .HasColumnName("AddressFullName").HasMaxLength(200).IsRequired();
                owned.Property(address => address.MobileNumber)
                    .HasColumnName("AddressMobileNumber").HasMaxLength(32).IsRequired();
                owned.Property(address => address.Governorate)
                    .HasColumnName("AddressGovernorate").HasMaxLength(120).IsRequired();
                owned.Property(address => address.City)
                    .HasColumnName("AddressCity").HasMaxLength(120).IsRequired();
                owned.Property(address => address.StreetAddress)
                    .HasColumnName("AddressStreetAddress").HasMaxLength(400).IsRequired();
                owned.Property(address => address.BuildingApt)
                    .HasColumnName("AddressBuildingApt").HasMaxLength(200);
                owned.Property(address => address.DeliveryNotes)
                    .HasColumnName("AddressDeliveryNotes").HasMaxLength(500);
            });

            entity.Property(order => order.Subtotal).HasPrecision(18, 2);
            entity.Property(order => order.DiscountAmount).HasPrecision(18, 2);
            entity.Property(order => order.DiscountCode).HasMaxLength(64);
            entity.Property(order => order.DeliveryFee).HasPrecision(18, 2);
            entity.Property(order => order.Total).HasPrecision(18, 2);
            entity.Property(order => order.Currency).HasMaxLength(3).IsRequired();

            entity.Property(order => order.PaymentMethod).HasMaxLength(32).IsRequired();
            entity.Property(order => order.PaymentStatus).HasConversion<string>().HasMaxLength(20);
            entity.Property(order => order.PaymentCollectedBy).HasMaxLength(450);
            entity.Property(order => order.PaymentCollectedAmount).HasPrecision(18, 2);
            entity.Property(order => order.Status).HasConversion<string>().HasMaxLength(20);
            entity.Property(order => order.RowVersion).IsRowVersion();

            entity.HasMany(order => order.Items)
                .WithOne(item => item.Order)
                .HasForeignKey(item => item.OrderId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasMany(order => order.StatusHistory)
                .WithOne(history => history.Order)
                .HasForeignKey(history => history.OrderId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(order => new { order.CustomerId, order.CreatedAtUtc });
            entity.HasIndex(order => order.Status);
            entity.HasIndex(order => order.GuestSessionId);
            entity.HasIndex(order => order.CreatedAtUtc);
        });

        modelBuilder.Entity<OrderItem>(entity =>
        {
            entity.ToTable("OrderItems", table =>
            {
                table.HasCheckConstraint("CK_OrderItems_Quantity", "[Quantity] > 0");
                table.HasCheckConstraint("CK_OrderItems_UnitPrice", "[UnitPrice] >= 0");
            });

            entity.HasKey(item => item.Id);
            entity.Property(item => item.Id).HasMaxLength(200);
            entity.Property(item => item.OrderId).HasMaxLength(64).IsRequired();
            entity.Property(item => item.LineKey).HasMaxLength(128).IsRequired();

            entity.Property(item => item.ProductId).HasMaxLength(64).IsRequired();
            entity.Property(item => item.Brand).HasMaxLength(200);
            entity.Property(item => item.VariantId).HasMaxLength(64).IsRequired();
            entity.Property(item => item.VariantSku).HasMaxLength(64).IsRequired();
            entity.Property(item => item.ShadeHex).HasMaxLength(16);
            entity.Property(item => item.Size).HasMaxLength(64);
            entity.Property(item => item.Image).HasMaxLength(500);
            entity.Property(item => item.UnitPrice).HasPrecision(18, 2);

            entity.OwnsOne(item => item.ProductName, owned => OwnLocalized(owned, "ProductName"));
            entity.OwnsOne(item => item.ShadeName, owned => OwnLocalized(owned, "ShadeName", 120));

            entity.HasIndex(item => item.OrderId);
            entity.HasIndex(item => item.ProductId);

            // Order lines keep their snapshot, but the catalog rows they refer to may be archived, never deleted.
            entity.HasOne<Product>()
                .WithMany()
                .HasForeignKey(item => item.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ProductVariant>()
                .WithMany()
                .HasForeignKey(item => item.VariantId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OrderStatusHistory>(entity =>
        {
            entity.ToTable("OrderStatusHistory");
            entity.HasKey(history => history.Id);
            entity.Property(history => history.Id).ValueGeneratedOnAdd();
            entity.Property(history => history.OrderId).HasMaxLength(64).IsRequired();
            entity.Property(history => history.Status).HasConversion<string>().HasMaxLength(20);
            entity.Property(history => history.Note).HasMaxLength(500);
            entity.HasIndex(history => history.OrderId);
        });

        modelBuilder.Entity<Invoice>(entity =>
        {
            entity.ToTable("Invoices");
            entity.HasKey(invoice => invoice.Id);
            entity.Property(invoice => invoice.Id).HasMaxLength(64);
            entity.Property(invoice => invoice.OrderId).HasMaxLength(64).IsRequired();
            entity.Property(invoice => invoice.InvoiceNumber)
                .HasMaxLength(32)
                .UseCollation(MachineKeyCollation)
                .IsRequired();
            entity.HasIndex(invoice => invoice.InvoiceNumber).IsUnique();
            entity.HasIndex(invoice => invoice.OrderId).IsUnique();

            entity.HasOne(invoice => invoice.Order)
                .WithOne(order => order.Invoice)
                .HasForeignKey<Invoice>(invoice => invoice.OrderId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
