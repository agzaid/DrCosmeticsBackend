using LumaBeauty.Infrastructure.Storage;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LumaBeauty.IntegrationTests.Infrastructure;

/// <summary>
/// The real application started as a deployment would run it: environment <c>Staging</c> (so production rules
/// apply: Secure cookies, security headers, no Swagger, no automatic migration or seeding, validated settings),
/// with every setting supplied through host settings that Program reads at startup. It owns an isolated database
/// whose schema is applied explicitly, the way the deployment script applies it.
/// </summary>
public sealed class StagingFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly Dictionary<string, string?> _overrides;

    /// <summary>The valid configuration (xUnit builds class fixtures through the single public constructor).</summary>
    public StagingFactory() : this(new Dictionary<string, string?>())
    {
    }

    private StagingFactory(Dictionary<string, string?> overrides) => _overrides = overrides;

    /// <summary>The same host with some settings replaced (or, with a null value, removed).</summary>
    public static StagingFactory With(Dictionary<string, string?> overrides) => new(overrides);

    public string DatabaseName { get; } = TestDatabase.NewName();

    public string WorkFolder => Path.Combine(Path.GetTempPath(), "luma-test-staging", DatabaseName);

    public string KeysPath => Path.Combine(WorkFolder, "keys");

    public string StoragePath => Path.Combine(WorkFolder, "storage");

    public string ImagesPath => Path.Combine(StoragePath, FileStorageOptions.DefaultImagesFolder);

    public string WebRootPath => Path.Combine(WorkFolder, "wwwroot");

    public string ApplicationConnectionString => TestDatabase.ConnectionStringFor(DatabaseName);

    /// <summary>A complete, valid production configuration. Individual tests remove or replace entries.</summary>
    public Dictionary<string, string?> ValidSettings() => new()
    {
        ["ConnectionStrings:Default"] = ApplicationConnectionString,
        ["Quotes:SigningKey"] = new string('a', 64),
        ["DataProtection:KeysPath"] = KeysPath,
        ["FileStorage:RootPath"] = StoragePath,
        ["AllowedHosts"] = "shop.example.com;localhost",
        ["Retention:Enabled"] = "false",
        ["Scraper:Schedule:Enabled"] = "false",
        ["Hosting:RedirectToHttps"] = "false",
        [WebHostDefaults.WebRootKey] = WebRootPath
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Staging");

        var settings = ValidSettings();
        foreach (var (key, value) in _overrides)
        {
            if (value is null)
            {
                settings.Remove(key);
            }
            else
            {
                settings[key] = value;
            }
        }

        foreach (var (key, value) in settings)
        {
            builder.UseSetting(key, value);
        }
    }

    async Task IAsyncLifetime.InitializeAsync()
    {
        Directory.CreateDirectory(WebRootPath);
        Directory.CreateDirectory(Path.Combine(WebRootPath, "assets"));
        await File.WriteAllTextAsync(
            Path.Combine(WebRootPath, "index.html"),
            "<!doctype html><html><head><title>Luma</title></head><body><div id=\"root\"></div></body></html>");
        await File.WriteAllTextAsync(Path.Combine(WebRootPath, "assets", "app-3f9a1c.js"), "console.log('luma');");

        await TestDatabase.CreateAsync(DatabaseName);

        // The schema is applied the way a deployment does it (outside the web application), never at startup.
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(ApplicationConnectionString)
            .Options;
        await using var context = new ApplicationDbContext(options);
        await context.Database.MigrateAsync();
    }

    /// <summary>xUnit's disposal of a class fixture.</summary>
    async Task IAsyncLifetime.DisposeAsync()
    {
        Dispose();
        await RemoveDatabaseAndFilesAsync();
    }

    /// <summary>
    /// Disposal by <c>await using</c>, which is how a test builds a one-off factory. Without this override only
    /// the base class's disposal ran and each such factory left its database behind.
    /// </summary>
    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await RemoveDatabaseAndFilesAsync();
    }

    private async Task RemoveDatabaseAndFilesAsync()
    {
        await TestDatabase.DropAsync(DatabaseName);

        if (Directory.Exists(WorkFolder))
        {
            Directory.Delete(WorkFolder, recursive: true);
        }
    }
}
