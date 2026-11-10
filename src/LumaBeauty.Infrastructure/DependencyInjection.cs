using System.Security.Cryptography;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Auth;
using LumaBeauty.Application.Catalog;
using LumaBeauty.Application.Checkout;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Customers;
using LumaBeauty.Application.Orders;
using LumaBeauty.Infrastructure.Checkout;
using LumaBeauty.Infrastructure.Email;
using LumaBeauty.Infrastructure.Identity;
using LumaBeauty.Infrastructure.Persistence;
using LumaBeauty.Infrastructure.PriceScraping;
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

        // A reset link and the token inside it live for the same time, so the text of the email is true.
        var passwordResetMinutes = Math.Clamp(configuration.GetValue("PasswordReset:TokenLifetimeMinutes", 60), 5, 1440);
        services.AddSingleton(new PasswordResetSettings(configuration["PasswordReset:LinkBaseUrl"], passwordResetMinutes));
        services.Configure<DataProtectionTokenProviderOptions>(options =>
            options.TokenLifespan = TimeSpan.FromMinutes(passwordResetMinutes));
        services.AddSingleton<PasswordResetThrottle>();
        services.AddEmail(configuration);

        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddSingleton<IClock, SystemClock>();
        services.AddScoped<ITransactionRunner, TransactionRunner>();

        RegisterDataAccess(services);
        services.AddPriceScraping(configuration);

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

    /// <summary>
    /// Repositories and read queries implement the Application layer's interfaces. Every public class in the
    /// Repositories and ReadQueries folders is registered (scoped) under each of those interfaces, so a new data
    /// access class needs no registration line.
    /// </summary>
    private static void RegisterDataAccess(IServiceCollection services)
    {
        var applicationAssembly = typeof(IUnitOfWork).Assembly;
        var dataAccessNamespaces = new[]
        {
            "LumaBeauty.Infrastructure.Repositories",
            "LumaBeauty.Infrastructure.ReadQueries"
        };

        foreach (var type in typeof(DependencyInjection).Assembly.GetExportedTypes())
        {
            if (type is not { IsClass: true, IsAbstract: false } || !dataAccessNamespaces.Contains(type.Namespace))
            {
                continue;
            }

            foreach (var contract in type.GetInterfaces().Where(contract => contract.Assembly == applicationAssembly))
            {
                services.AddScoped(contract, type);
            }
        }
    }

    /// <summary>
    /// Every public class in the Application layer whose name ends in "Handler" is one use case, registered (scoped)
    /// as itself. A new use case needs no registration line.
    /// </summary>
    private static void RegisterHandlers(IServiceCollection services)
    {
        foreach (var type in typeof(IUnitOfWork).Assembly.GetExportedTypes())
        {
            if (type is { IsClass: true, IsAbstract: false } && type.Name.EndsWith("Handler", StringComparison.Ordinal))
            {
                services.AddScoped(type);
            }
        }
    }
}
