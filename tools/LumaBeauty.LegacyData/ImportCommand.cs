using System.Globalization;
using LumaBeauty.Infrastructure.Persistence;
using LumaBeauty.Infrastructure.Seed;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace LumaBeauty.LegacyData;

internal static class ImportCommand
{
    public static async Task<int> RunAsync(
        ToolOptions options, ConnectionTarget target, ToolOutput console, CancellationToken cancellationToken)
    {
        var dataset = await LegacyDataset.ReadFileAsync(options.Source, cancellationToken);

        var dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(options.Connection)
            .Options;
        await using var db = new ApplicationDbContext(dbOptions);

        console.Line($"Legacy import: scope {options.Scope.ToString().ToLowerInvariant()}{(options.DryRun ? ", DRY RUN" : string.Empty)}");
        console.Line($"  source: {options.Source}");
        console.Line($"  target: {target}");

        var importer = new LegacyDataImporter(db, NullLogger.Instance);
        var result = await importer.ImportAsync(dataset, options.Scope, options.DryRun, cancellationToken);

        console.Line();
        Print(console, "categories", result.Categories);
        Print(console, "brands (incl. created missing brands)", result.Brands);
        Print(console, "banners", result.Banners);
        Print(console, "coupons", result.DiscountCodes);
        Print(console, "products", result.Products);
        Print(console, "variants", result.Variants);
        Print(console, "product images", result.ProductImages);
        if (options.Scope == LegacyImportScope.Full)
        {
            Print(console, "orders", result.Orders);
            Print(console, "order items", result.OrderItems);
            Print(console, "order status history rows", result.OrderStatusHistoryRows);
            console.Line(result.OrderNumberSeqRestartedAt is { } restarted
                ? $"  order number sequence restarted at {restarted.ToString(CultureInfo.InvariantCulture)}"
                : "  order number sequence left as it was (already past every imported number)");
        }

        console.Line();
        console.Line(result.DryRun
            ? "Dry run: everything above was written inside one transaction that was rolled back. Nothing changed."
            : "Import committed in one transaction. Run 'reconcile' to prove the target equals the source.");
        return LegacyDataCommands.Success;
    }

    private static void Print(ToolOutput console, string label, int count) =>
        console.Line($"  {label,-42} {count.ToString(CultureInfo.InvariantCulture),6}");
}
