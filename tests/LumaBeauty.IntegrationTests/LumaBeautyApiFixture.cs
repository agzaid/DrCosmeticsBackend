using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Auth;
using LumaBeauty.Application.Chatbot;
using LumaBeauty.Application.Common;
using LumaBeauty.Infrastructure.Storage;
using LumaBeauty.Infrastructure.Persistence;
using LumaBeauty.Infrastructure.Seed;
using LumaBeauty.Infrastructure.Checkout;
using LumaBeauty.Infrastructure.Maintenance;
using LumaBeauty.Infrastructure.PriceScraping;
using LumaBeauty.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// One isolated SQL Server database per test class. Creation and cleanup go exclusively through
/// <see cref="TestDatabase"/>, which only accepts names matching <c>LumaBeauty_Test_&lt;32 hex&gt;</c>.
/// </summary>
public sealed class LumaBeautyApiFixture : WebApplicationFactory<Program>, IAsyncLifetime
{
    public string DatabaseName { get; } = TestDatabase.NewName();

    /// <summary>Fault injection and command tracing against the real SQL pipeline (inert unless armed).</summary>
    public FaultPlan Faults { get; } = new();

    /// <summary>Everything the application logged, for credential-hygiene assertions.</summary>
    public CapturedLogs Logs { get; } = new();

    /// <summary>The price scraper's network, scripted: no test ever fetches a page of another shop.</summary>
    public FakePriceFetcher PriceFetcher { get; } = new();

    /// <summary>Outgoing mail, captured: a test reads its reset link from here instead of from an inbox.</summary>
    public FakeEmailSender Emails { get; } = new();

    /// <summary>The shopping assistant's AI provider, scripted: no test ever reaches a real model (see <see cref="FakeAiChatClient"/>).</summary>
    public FakeAiChatClient Ai { get; } = new();

    public const string ResetLinkBase = "https://shop.example.test";

    public string ApplicationConnectionString => TestDatabase.ConnectionStringFor(DatabaseName);

    /// <summary>Opt-in release gate: run every application connection with only the runtime grant.</summary>
    public RuntimeGrantInterceptor RuntimeGrant { get; } = new();

    private IAsyncDisposable? _runtimePrincipal;

    /// <summary>
    /// Per-run storage root (it holds the images and documents folders) under the system temp directory: never the
    /// source tree, and never the folder appsettings.Development.json names for the developer.
    /// </summary>
    public string StorageRoot => Path.Combine(Path.GetTempPath(), "luma-test-storage", DatabaseName);

    public string ImagesPath => Path.Combine(StorageRoot, FileStorageOptions.DefaultImagesFolder);

    public string DocumentsPath => Path.Combine(StorageRoot, FileStorageOptions.DefaultDocumentsFolder);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");

        // Read while the application is built (Program reads these before the in-memory source below exists), so they
        // are host settings. Without them a whole test class shares one loopback address and hits the flood ceiling.
        builder.UseSetting("RateLimits:AuthPermitLimit", "10000");
        builder.UseSetting("RateLimits:CheckoutPermitLimit", "10000");
        builder.UseSetting("RateLimits:ChatSessionPermitLimit", "10000");
        builder.UseSetting("RateLimits:ChatMessagePermitLimit", "10000");
        builder.UseSetting("RateLimits:ChatEventPermitLimit", "10000");

        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = ApplicationConnectionString,
                ["Database:MigrateOnStartup"] = "false",
                ["Seed:Catalog"] = "false",
                ["DemoSeed:Enabled"] = "false",
                ["AdminSetup:Email"] = string.Empty,
                ["AdminSetup:Password"] = string.Empty,
                ["Quotes:SigningKey"] = "integration-test-signing-key-0123456789abcdef",
                ["RateLimits:AuthPermitLimit"] = "10000",
                ["RateLimits:CheckoutPermitLimit"] = "10000",
                ["FileStorage:RootPath"] = StorageRoot,

                // The assistant: a provider with a key (not a secret, and never used: the client below is a fake) so it
                // can be switched on; pacing and caching off so a test is not slowed or surprised by either.
                ["Chatbot:Provider"] = "openai",
                ["Chatbot:Providers:openai:BaseUrl"] = "https://ai.example.test/v1",
                ["Chatbot:Providers:openai:ApiKey"] = "integration-test-key-not-a-secret",
                ["Chatbot:Providers:openai:DefaultModel"] = "test-model",
                ["Chatbot:Providers:openai:InputUsdPerMillionTokens"] = "1",
                ["Chatbot:Providers:openai:OutputUsdPerMillionTokens"] = "2",

                // A second provider, configured in every way except the key: the administration page must show it as not
                // usable and refuse to switch it on, and nothing can make it answer.
                ["Chatbot:Providers:keyless:BaseUrl"] = "https://keyless.example.test/v1",
                ["Chatbot:Providers:keyless:ApiKey"] = string.Empty,
                ["Chatbot:Providers:keyless:DefaultModel"] = "keyless-model",
                ["Chatbot:Limits:MinSecondsBetweenMessages"] = "0",
                ["Chatbot:SettingsCacheSeconds"] = "0",
                ["RateLimits:ChatSessionPermitLimit"] = "10000",
                ["RateLimits:ChatMessagePermitLimit"] = "10000",
                ["RateLimits:ChatEventPermitLimit"] = "10000"
            });
        });

        builder.ConfigureLogging(logging =>
        {
            logging.SetMinimumLevel(LogLevel.Debug);
            logging.AddProvider(Logs);
        });

        // Program reads its configuration before this factory's overrides are merged, so the data-access
        // registration is replaced explicitly: tests must never touch the operational database.
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<ApplicationDbContext>>();
            services.RemoveAll<ApplicationDbContext>();

            // Waiting for an in-flight duplicate is bounded by one second so the bound itself is testable,
            // and the background purge never races a test: retention is exercised by calling the purger.
            services.RemoveAll<IdempotencyOptions>();
            services.AddSingleton(new IdempotencyOptions(ReservationTimeoutSeconds: 120, LockTimeoutSeconds: 1));
            services.RemoveAll<RetentionOptions>();
            services.AddSingleton(new RetentionOptions(Enabled: false));

            // The automatic price check's timer never races a test either: its runner is called directly, and the pause
            // between pages (a courtesy to other shops' servers) would only slow the tests down.
            services.RemoveAll<ScraperOptions>();
            services.AddSingleton(new ScraperOptions { Schedule = new ScraperScheduleOptions { PauseMilliseconds = 0 } });

            // Program resolves the storage root before these configuration overrides exist, so the options are
            // replaced directly; uploads from tests must never land in the source tree or the developer's folder.
            services.RemoveAll<FileStorageOptions>();
            services.AddSingleton(new FileStorageOptions(
                StorageRoot,
                FileStorageOptions.DefaultImagesFolder,
                FileStorageOptions.DefaultDocumentsFolder,
                FileStorageOptions.DefaultPublicBasePath));

            services.AddSingleton(RuntimeGrant);

            // The price scraper never reaches the network from a test: its pages are scripted (FakePriceFetcher).
            services.RemoveAll<IPriceFetcher>();
            services.AddSingleton<IPriceFetcher>(PriceFetcher);

            // Mail never leaves a test either. The link base is fixed so a test can tell which address a link points to.
            services.RemoveAll<IEmailSender>();
            services.AddSingleton<IEmailSender>(Emails);
            services.RemoveAll<PasswordResetSettings>();
            services.AddSingleton(new PasswordResetSettings(ResetLinkBase, TokenLifetimeMinutes: 60));

            // Nor does a model: the assistant's provider is scripted (FakeAiChatClient).
            services.RemoveAll<IAiChatClient>();
            services.AddSingleton<IAiChatClient>(Ai);

            services.AddSingleton(provider => new FaultCommandInterceptor(
                Faults, provider.GetRequiredService<IHttpContextAccessor>()));
            services.AddSingleton(provider => new FaultTransactionInterceptor(
                Faults, provider.GetRequiredService<IHttpContextAccessor>()));

            services.AddDbContext<ApplicationDbContext>((provider, options) =>
                options
                    .UseSqlServer(
                        ApplicationConnectionString,
                        sql => sql.EnableRetryOnFailure(3, TimeSpan.FromMilliseconds(250), null))
                    .AddInterceptors(
                        provider.GetRequiredService<FaultCommandInterceptor>(),
                        provider.GetRequiredService<FaultTransactionInterceptor>(),
                        provider.GetRequiredService<RuntimeGrantInterceptor>()));
        });
    }

    async Task IAsyncLifetime.InitializeAsync()
    {
        await TestDatabase.CreateAsync(DatabaseName);

        _ = CreateClient();

        using var scope = Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await dbContext.Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<DevDataSeeder>().SeedAsync();

        if (RuntimeGrantInterceptor.Requested)
        {
            // Start-up work above ran with full rights, as a deployment's schema step does. From here on the
            // application is limited to what the real grant script gives its identity.
            _runtimePrincipal = await WindowsPrincipals.UseAsync(WindowsPrincipals.Runtime);
            await SqlScriptRunner.RunAsync(
                ApplicationConnectionString,
                "grant-runtime-access.sql",
                new Dictionary<string, string>
                {
                    ["DatabaseName"] = DatabaseName,
                    ["AppPrincipal"] = WindowsPrincipals.Runtime
                });
            RuntimeGrant.User = WindowsPrincipals.Runtime;

            // The gate must demonstrably be on: connections made by the application now are the runtime user,
            // and a schema change through one of them is refused.
            using var check = Services.CreateScope();
            var probe = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var user = (await probe.Database.SqlQuery<string>($"SELECT USER_NAME() AS [Value]").ToListAsync()).Single();
            if (!string.Equals(user, WindowsPrincipals.Runtime, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"The runtime-grant gate is not active: the application connects as '{user}'.");
            }

            var refused = await Assert.ThrowsAnyAsync<Exception>(
                () => probe.Database.ExecuteSqlRawAsync("CREATE TABLE dbo.gate_probe (Id int)"));
            Assert.Contains("permission", refused.ToString(), StringComparison.OrdinalIgnoreCase);
        }
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        RuntimeGrant.User = null;
        await TestDatabase.DropAsync(DatabaseName);
        Dispose();

        if (_runtimePrincipal is not null)
        {
            await _runtimePrincipal.DisposeAsync();
        }

        if (Directory.Exists(StorageRoot))
        {
            Directory.Delete(StorageRoot, recursive: true);
        }
    }
}

[CollectionDefinition("api")]
public sealed class ApiCollection : ICollectionFixture<LumaBeautyApiFixture>;
