using LumaBeauty.Domain.Catalog;
using LumaBeauty.Domain.Checkout;
using LumaBeauty.Domain.Competitors;
using LumaBeauty.Domain.Customers;
using LumaBeauty.Domain.Files;
using LumaBeauty.Domain.Inventory;
using LumaBeauty.Domain.Orders;
using LumaBeauty.Domain.Promotions;
using LumaBeauty.Domain.Settings;
using LumaBeauty.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.Persistence;

public sealed partial class ApplicationDbContext : IdentityDbContext<ApplicationUser>
{
    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : base(options)
    {
    }

    public DbSet<Product> Products => Set<Product>();
    public DbSet<ProductVariant> ProductVariants => Set<ProductVariant>();
    public DbSet<ProductImage> ProductImages => Set<ProductImage>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Brand> Brands => Set<Brand>();

    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderItem> OrderItems => Set<OrderItem>();
    public DbSet<OrderStatusHistory> OrderStatusHistory => Set<OrderStatusHistory>();
    public DbSet<Invoice> Invoices => Set<Invoice>();

    public DbSet<DiscountCode> DiscountCodes => Set<DiscountCode>();
    public DbSet<DiscountRedemption> DiscountRedemptions => Set<DiscountRedemption>();
    public DbSet<PromotionalBanner> PromotionalBanners => Set<PromotionalBanner>();

    public DbSet<CompetitorLink> CompetitorLinks => Set<CompetitorLink>();
    public DbSet<CompetitorPrice> CompetitorPrices => Set<CompetitorPrice>();
    public DbSet<ScraperSchedule> ScraperSchedules => Set<ScraperSchedule>();

    public DbSet<CustomerAddress> CustomerAddresses => Set<CustomerAddress>();
    public DbSet<WishlistItem> WishlistItems => Set<WishlistItem>();
    public DbSet<CodWatchEntry> CodWatchEntries => Set<CodWatchEntry>();
    public DbSet<CodWatchAlert> CodWatchAlerts => Set<CodWatchAlert>();

    public DbSet<InventoryAdjustment> InventoryAdjustments => Set<InventoryAdjustment>();

    public DbSet<CheckoutIdempotency> CheckoutIdempotency => Set<CheckoutIdempotency>();
    public DbSet<GuestSession> GuestSessions => Set<GuestSession>();

    public DbSet<StoredFile> StoredFiles => Set<StoredFile>();

    public DbSet<StoreSettings> StoreSettings => Set<StoreSettings>();

    public DbSet<DeliveryZoneFee> DeliveryZoneFees => Set<DeliveryZoneFee>();

    public const string MachineKeyCollation = "Latin1_General_100_BIN2";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.HasSequence<long>("OrderNumberSeq").StartsAt(100001).IncrementsBy(1);
        modelBuilder.HasSequence<long>("InvoiceNumberSeq").StartsAt(1).IncrementsBy(1);

        ConfigureCatalog(modelBuilder);
        ConfigureOrders(modelBuilder);
        ConfigurePromotions(modelBuilder);
        ConfigureCompetitors(modelBuilder);
        ConfigureCustomers(modelBuilder);
        ConfigureCheckout(modelBuilder);
        ConfigureFiles(modelBuilder);
        ConfigureChat(modelBuilder);
        ConfigureSettings(modelBuilder);
        ConfigureIdentityModel(modelBuilder);
    }
}
