using System.Security.Cryptography;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Auth;
using LumaBeauty.Application.Catalog;
using LumaBeauty.Application.Checkout;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Customers;
using LumaBeauty.Application.Orders;
using LumaBeauty.Infrastructure.Checkout;
using LumaBeauty.Infrastructure.Identity;
using LumaBeauty.Infrastructure.Persistence;
using LumaBeauty.Infrastructure.ReadQueries;
using LumaBeauty.Infrastructure.Repositories;
using LumaBeauty.Infrastructure.Maintenance;
using LumaBeauty.Infrastructure.Seed;
using LumaBeauty.Infrastructure.Storage;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace LumaBeauty.Infrastructure;

public sealed record GuestSessionOptions(TimeSpan Lifetime);

public static class DependencyInjection
{
    public static IServiceCollection AddLumaBeautyInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration,
        string contentRoot,
        bool isDevelopment)
    {
        var connectionString = configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("ConnectionStrings:Default is not configured.");

        services.AddDbContext<ApplicationDbContext>(options =>
            options.UseSqlServer(
                connectionString,
                sql => sql.EnableRetryOnFailure(3, TimeSpan.FromSeconds(5), null)));

        services
            .AddIdentityCore<ApplicationUser>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.Password.RequiredLength = 8;
                options.Password.RequireDigit = false;
                options.Password.RequireLowercase = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireNonAlphanumeric = false;
                options.Lockout.AllowedForNewUsers = true;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
                options.SignIn.RequireConfirmedAccount = false;
            })
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddSignInManager()
            .AddDefaultTokenProviders();

        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddSingleton<IClock, SystemClock>();
        services.AddScoped<ITransactionRunner, TransactionRunner>();

        services.AddScoped<IProductRepository, ProductRepository>();
        services.AddScoped<IOrderRepository, OrderRepository>();
        services.AddScoped<IDiscountRepository, DiscountRepository>();
        services.AddScoped<IInventoryRepository, InventoryRepository>();
        services.AddScoped<ICustomerAddressRepository, CustomerAddressRepository>();
        services.AddScoped<IWishlistRepository, WishlistRepository>();
        services.AddScoped<IBannerRepository, BannerRepository>();

        services.AddScoped<IProductReadQueries, ProductReadQueries>();
        services.AddScoped<IOrderReadQueries, OrderReadQueries>();
        services.AddScoped<IPromotionReadQueries, PromotionReadQueries>();
        services.AddScoped<IAdminOrderReadQueries, AdminOrderReadQueries>();
        services.AddScoped<IAdminMetricsQueries, AdminMetricsQueries>();

        services.AddScoped<IIdempotencyStore, IdempotencyStore>();
        services.AddScoped<IGuestSessionStore, GuestSessionStore>();
        services.AddScoped<IOrderNumberGenerator, OrderNumberGenerator>();
        services.AddScoped<IQuoteTokenService, QuoteTokenService>();
        services.AddScoped<IAccountService, AccountService>();
        services.AddScoped<IImageStorage, LocalImageStorage>();
        services.AddScoped<DevDataSeeder>();

        services.AddSingleton(new PricingSettings(
            configuration.GetValue("Pricing:FreeShippingThreshold", 600m),
            configuration.GetValue("Pricing:StandardShippingFee", 50m),
            configuration.GetValue("Pricing:QuoteLifetimeMinutes", 15)));

        services.AddSingleton(new IdempotencyOptions(
            configuration.GetValue("Checkout:ReservationTimeoutSeconds", 120),
            configuration.GetValue("Checkout:LockTimeoutSeconds", 10)));

        services.AddSingleton(new RetentionOptions(
            configuration.GetValue("Retention:Enabled", true),
            configuration.GetValue("Retention:IdempotencyDays", 30),
            configuration.GetValue("Retention:AbandonedReservationDays", 1),
            configuration.GetValue("Retention:GuestSessionGraceDays", 7),
            configuration.GetValue("Retention:IntervalMinutes", 360),
            configuration.GetValue("Retention:BatchSize", 1000)));
        services.AddScoped<RetentionPurger>();
        services.AddHostedService<RetentionService>();

        services.AddSingleton(new GuestSessionOptions(
            TimeSpan.FromDays(configuration.GetValue("Guest:SessionDays", 30))));

        var uploadRoot = configuration["Uploads:RootPath"];
        services.AddSingleton(new ImageStorageOptions(
            string.IsNullOrWhiteSpace(uploadRoot)
                ? Path.Combine(contentRoot, "App_Data", "uploads")
                : Path.GetFullPath(uploadRoot, contentRoot),
            configuration["Uploads:PublicBasePath"] ?? "/media"));

        var signingKey = configuration["Quotes:SigningKey"];
        if (string.IsNullOrWhiteSpace(signingKey))
        {
            if (!isDevelopment)
            {
                throw new InvalidOperationException("Quotes:SigningKey is required outside Development.");
            }

            signingKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        }

        services.AddSingleton(new QuoteSigningKey(signingKey));

        RegisterHandlers(services);
        return services;
    }

    private static void RegisterHandlers(IServiceCollection services)
    {
        services.AddScoped<GetProductsQueryHandler>();
        services.AddScoped<GetProductDetailsQueryHandler>();
        services.AddScoped<GetReferenceDataQueryHandler>();

        services.AddScoped<QuoteCheckoutQueryHandler>();
        services.AddScoped<PlaceOrderCommandHandler>();
        services.AddScoped<GetOrderQueryHandler>();
        services.AddScoped<GetCheckoutAttemptQueryHandler>();
        services.AddScoped<GetCustomerOrdersQueryHandler>();
        services.AddScoped<CancelOrderCommandHandler>();
        services.AddScoped<ChangeOrderStatusCommandHandler>();
        services.AddScoped<CollectPaymentCommandHandler>();
        services.AddScoped<GetAdminOrdersQueryHandler>();
        services.AddScoped<GetAdminMetricsQueryHandler>();

        services.AddScoped<RegisterCustomerCommandHandler>();
        services.AddScoped<LoginCommandHandler>();
        services.AddScoped<GetCurrentUserQueryHandler>();

        services.AddScoped<GetAddressesQueryHandler>();
        services.AddScoped<AddAddressCommandHandler>();
        services.AddScoped<DeleteAddressCommandHandler>();
        services.AddScoped<GetWishlistQueryHandler>();
        services.AddScoped<AddWishlistCommandHandler>();
        services.AddScoped<RemoveWishlistCommandHandler>();

        services.AddScoped<GetAdminProductsQueryHandler>();
        services.AddScoped<CreateProductCommandHandler>();
        services.AddScoped<UpdateProductCommandHandler>();
        services.AddScoped<ArchiveProductCommandHandler>();
        services.AddScoped<AdjustInventoryCommandHandler>();
        services.AddScoped<GetDiscountsQueryHandler>();
        services.AddScoped<CreateDiscountCommandHandler>();
        services.AddScoped<ArchiveDiscountCommandHandler>();
        services.AddScoped<SaveBannersCommandHandler>();
        services.AddScoped<UploadImageCommandHandler>();
    }
}
