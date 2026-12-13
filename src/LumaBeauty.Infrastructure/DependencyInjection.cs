using System.Security.Cryptography;
using LumaBeauty.Application.Chatbot;
using LumaBeauty.Application.Chatbot.Engine;
using LumaBeauty.Infrastructure.Chatbot;
using FluentValidation;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Auth;
using LumaBeauty.Application.Checkout;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.Common.Validation;
using LumaBeauty.Application.Files;
using LumaBeauty.Application.Orders;
using LumaBeauty.Infrastructure.Checkout;
using LumaBeauty.Infrastructure.Email;
using LumaBeauty.Infrastructure.Identity;
using LumaBeauty.Infrastructure.Persistence;
using LumaBeauty.Infrastructure.PriceScraping;
using LumaBeauty.Infrastructure.ReadQueries;
using LumaBeauty.Infrastructure.Repositories;
using LumaBeauty.Infrastructure.Maintenance;
using LumaBeauty.Infrastructure.Mediation;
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
                options.Tokens.PasswordResetTokenProvider = PasswordResetTokenProvider.Name;
            })
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddTokenProvider<PasswordResetTokenProvider>(PasswordResetTokenProvider.Name);

        // A reset link and the token inside it live for the same time, so the text of the email is true.
        var passwordResetMinutes = Math.Clamp(configuration.GetValue("PasswordReset:TokenLifetimeMinutes", 60), 5, 1440);
        services.AddSingleton(new PasswordResetSettings(configuration["PasswordReset:LinkBaseUrl"], passwordResetMinutes));
        services.AddSingleton(new AuthKeys(ResolveSecret(configuration, "Jwt:SigningKey", isDevelopment)));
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
        services.AddScoped<IInvoiceIssuer, InvoiceIssuer>();
        services.AddScoped<IQuoteTokenService, QuoteTokenService>();
        services.AddScoped<IAccountService, AccountService>();
        services.AddScoped<IFileStorage, LocalFileStorage>();
        services.AddScoped<DevDataSeeder>();

        // The shopping assistant. Which AI provider answers is configuration (Chatbot:Providers), behind one abstraction
        // (IAiChatClient); a key is read from configuration at the moment of a call and goes nowhere but to its provider.
        // The HTTP client never follows a redirect: a header carrying a key must not be re-sent to a host the provider
        // did not name.
        services.Configure<ChatbotOptions>(configuration.GetSection(ChatbotOptions.SectionName));
        services.AddSingleton<IChatbotRuntime, ChatbotRuntime>();
        services
            .AddHttpClient(AiChatClient.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                AutomaticDecompression = System.Net.DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                ConnectTimeout = TimeSpan.FromSeconds(10)
            })
            .ConfigureHttpClient(client => client.Timeout = Timeout.InfiniteTimeSpan);
        services.AddSingleton<IAiChatClient, AiChatClient>();
        services.AddScoped<ChatToolbox>();
        services.AddScoped<ChatTurnRunner>();

        services.AddSingleton(new QuoteSettings(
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
            configuration.GetValue("Retention:BatchSize", 1000),
            configuration.GetValue("Retention:ChatSessionDays", 90),
            configuration.GetValue("Retention:ChatUsageDays", 400)));
        services.AddScoped<RetentionPurger>();
        services.AddHostedService<RetentionService>();

        services.AddSingleton(new GuestSessionOptions(
            TimeSpan.FromDays(configuration.GetValue("Guest:SessionDays", 30))));

        services.AddSingleton(FileStorageOptions.FromConfiguration(configuration, contentRoot));

        services.AddSingleton(new QuoteSigningKey(ResolveSecret(configuration, "Quotes:SigningKey", isDevelopment)));

        RegisterHandlers(services);
        services.AddLocalization();
        services.AddValidatorsFromAssembly(typeof(IUnitOfWork).Assembly, includeInternalTypes: false);
        return services;
    }

    /// <summary>
    /// A signing secret from configuration. Production refuses to start without one (ProductionSettings names the
    /// problem first); Development generates a throwaway so a fresh checkout runs, at the price of signing everyone
    /// out when it restarts.
    /// </summary>
    private static string ResolveSecret(IConfiguration configuration, string key, bool isDevelopment)
    {
        var secret = configuration[key];
        if (!string.IsNullOrWhiteSpace(secret))
        {
            return secret;
        }

        if (!isDevelopment)
        {
            throw new InvalidOperationException($"{key} is required outside Development.");
        }

        return Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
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
    /// Every public Application class that implements <see cref="IRequestHandler{TRequest,TResponse}"/> is one use
    /// case, registered (scoped) against that closed interface. A new use case needs no registration line: the
    /// mediator finds it by its request type.
    /// </summary>
    private static void RegisterHandlers(IServiceCollection services)
    {
        services.AddScoped<IMediator, Mediator>();

        foreach (var type in typeof(IUnitOfWork).Assembly.GetExportedTypes())
        {
            if (type is not { IsClass: true, IsAbstract: false })
            {
                continue;
            }

            foreach (var contract in type.GetInterfaces())
            {
                if (contract.IsGenericType
                    && contract.GetGenericTypeDefinition() == typeof(IRequestHandler<,>))
                {
                    services.AddScoped(contract, type);
                }
            }
        }

        // Registration order is pipeline order: the first behaviour registered runs outermost.
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));
    }
}
