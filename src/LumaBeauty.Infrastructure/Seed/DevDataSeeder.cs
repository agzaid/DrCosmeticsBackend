using System.Reflection;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LumaBeauty.Infrastructure.Seed;

/// <summary>
/// Development sample data. The snapshot is copied from the prototype's <c>data/db.json</c> so IDs and
/// content match exactly; the seeder is idempotent and never overwrites existing rows. The mapping itself
/// lives in <see cref="LegacyDataImporter"/>, which is also what the production cutover tool runs.
/// </summary>
public sealed class DevDataSeeder
{
    private readonly ApplicationDbContext _db;
    private readonly ILogger<DevDataSeeder> _logger;

    public DevDataSeeder(ApplicationDbContext db, ILogger<DevDataSeeder> logger)
    {
        _db = db;
        _logger = logger;
    }

    /// <summary>The embedded catalog and order snapshots combined into one dataset (verbatim slices of <c>db.json</c>).</summary>
    public static async Task<LegacyDataset> LoadEmbeddedDatasetAsync(CancellationToken cancellationToken = default)
    {
        var dataset = await ReadResourceAsync("dev-catalog.json", cancellationToken);
        var orders = await ReadResourceAsync("dev-orders.json", cancellationToken);
        dataset.Orders = orders.Orders;
        return dataset;
    }

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        var hasProducts = await _db.Products.AnyAsync(cancellationToken);
        var hasOrders = await _db.Orders.AnyAsync(cancellationToken);

        if (hasProducts)
        {
            _logger.LogInformation("Catalog already seeded; skipping.");
        }

        if (hasOrders)
        {
            if (!hasProducts)
            {
                _logger.LogWarning("Orders exist without a catalog; the catalog was not seeded.");
            }

            return;
        }

        var dataset = await LoadEmbeddedDatasetAsync(cancellationToken);
        var importer = new LegacyDataImporter(_db, _logger);
        if (hasProducts)
        {
            await importer.ImportOrdersAsync(dataset, cancellationToken);
        }
        else
        {
            await importer.ImportAsync(dataset, LegacyImportScope.Full, dryRun: false, cancellationToken);
        }
    }

    private static async Task<LegacyDataset> ReadResourceAsync(string resourceName, CancellationToken cancellationToken)
    {
        var fullName = $"LumaBeauty.Infrastructure.Seed.{resourceName}";
        await using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(fullName)
            ?? throw new InvalidOperationException($"Seed resource '{fullName}' was not found.");

        return await LegacyDataset.ReadAsync(stream, cancellationToken);
    }
}
