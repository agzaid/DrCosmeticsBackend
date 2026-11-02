using LumaBeauty.Infrastructure.Checkout;
using LumaBeauty.Infrastructure.Seed;
using LumaBeauty.LegacyData;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// The controlled legacy import: what it writes, when it refuses, that it is all-or-nothing, and how it keeps
/// generated order numbers clear of imported ones. Datasets come from the embedded snapshots.
/// </summary>
public sealed class LegacyDataImportTests : IClassFixture<LegacyDatabaseFixture>, IAsyncLifetime
{
    private readonly LegacyDatabaseFixture _database;
    private readonly List<string> _sourceFiles = new();

    public LegacyDataImportTests(LegacyDatabaseFixture database)
    {
        _database = database;
    }

    public Task InitializeAsync() => _database.ResetAsync();

    public Task DisposeAsync()
    {
        foreach (var file in _sourceFiles)
        {
            File.Delete(file);
        }

        return Task.CompletedTask;
    }

    [Fact]
    public async Task Full_import_then_reconcile_passes_with_zero_differences()
    {
        var dataset = await LegacyTestTool.LoadDatasetAsync();
        var source = await SourceFileAsync(dataset);

        var import = await LegacyTestTool.RunAsync(
            ["import", "--source", source, "--connection", _database.ConnectionString, "--scope", "full"]);
        var reconcile = await LegacyTestTool.RunAsync(
            ["reconcile", "--source", source, "--connection", _database.ConnectionString, "--scope", "full"]);

        Assert.True(import.ExitCode == 0, import.All);
        Assert.True(reconcile.ExitCode == 0, reconcile.All);
        Assert.Contains("RESULT: PASS", reconcile.Output);
        Assert.DoesNotContain("FAIL", reconcile.Output);
        Assert.Contains("not imported by design (identity accounts are created by admin setup)", reconcile.Output);

        var counts = await _database.RowCountsAsync();
        Assert.Equal(dataset.Products.Count, counts["Products"]);
        Assert.Equal(dataset.Products.Sum(product => product.Variants.Count), counts["ProductVariants"]);
        Assert.Equal(dataset.Orders.Count, counts["Orders"]);
        Assert.Equal(dataset.Orders.Sum(order => order.Items.Count), counts["OrderItems"]);
        Assert.Equal(dataset.Orders.Sum(order => order.StatusHistory.Count), counts["OrderStatusHistory"]);
    }

    [Fact]
    public async Task Catalog_import_reconciles_as_catalog_and_full_reconcile_reports_the_missing_orders()
    {
        var dataset = await LegacyTestTool.LoadDatasetAsync();
        var source = await SourceFileAsync(dataset);

        var import = await LegacyTestTool.RunAsync(
            ["import", "--source", source, "--connection", _database.ConnectionString, "--scope", "catalog"]);
        var catalog = await LegacyTestTool.RunAsync(
            ["reconcile", "--source", source, "--connection", _database.ConnectionString, "--scope", "catalog"]);
        var full = await LegacyTestTool.RunAsync(
            ["reconcile", "--source", source, "--connection", _database.ConnectionString, "--scope", "full"]);

        Assert.True(import.ExitCode == 0, import.All);
        Assert.True(catalog.ExitCode == 0, catalog.All);
        Assert.Contains("RESULT: PASS", catalog.Output);

        Assert.Equal(1, full.ExitCode);
        Assert.Contains("RESULT: FAIL", full.Output);
        foreach (var order in dataset.Orders)
        {
            Assert.Contains($"orders[{order.Id}]: missing in SQL", full.Output);
        }

        Assert.Equal(0, await _database.ScalarAsync<int>("SELECT COUNT(*) FROM Orders"));
    }

    [Theory]
    [InlineData(LegacyImportScope.Catalog)]
    [InlineData(LegacyImportScope.Full)]
    public async Task Import_into_a_database_that_already_holds_data_is_refused_and_changes_nothing(LegacyImportScope existing)
    {
        var dataset = await LegacyTestTool.LoadDatasetAsync();
        var source = await SourceFileAsync(dataset);
        await _database.ImportAsync(dataset, existing);
        var before = await _database.RowCountsAsync();
        var sequenceBefore = await _database.SequenceValueAsync();

        var refused = await LegacyTestTool.RunAsync(
            ["import", "--source", source, "--connection", _database.ConnectionString, "--scope", "full"]);

        Assert.Equal(2, refused.ExitCode);
        Assert.Contains("Refusing to import", refused.Error);
        Assert.Equal(before, await _database.RowCountsAsync());
        Assert.Equal(sequenceBefore, await _database.SequenceValueAsync());

        await using var db = _database.NewContext();
        await Assert.ThrowsAsync<LegacyImportRefusedException>(
            () => _database.NewImporter(db).ImportAsync(dataset, LegacyImportScope.Catalog));
    }

    [Fact]
    public async Task Order_item_that_references_an_unknown_variant_leaves_the_database_exactly_as_it_was()
    {
        var dataset = await LegacyTestTool.LoadDatasetAsync();
        dataset.Orders[^1].Items[0].VariantId = "var-that-does-not-exist";

        await AssertImportFailsAtomicallyAsync(dataset);
    }

    [Fact]
    public async Task Duplicate_sku_in_the_last_product_leaves_the_database_exactly_as_it_was()
    {
        var dataset = await LegacyTestTool.LoadDatasetAsync();
        dataset.Products[^1].Variants[0].Sku = dataset.Products[0].Variants[0].Sku;

        await AssertImportFailsAtomicallyAsync(dataset);
    }

    [Fact]
    public async Task Dry_run_reports_the_counts_and_writes_nothing()
    {
        var dataset = await LegacyTestTool.LoadDatasetAsync();
        var source = await SourceFileAsync(dataset);
        var before = await _database.RowCountsAsync();

        var run = await LegacyTestTool.RunAsync(
            ["import", "--source", source, "--connection", _database.ConnectionString, "--dry-run"]);

        Assert.True(run.ExitCode == 0, run.All);
        Assert.Contains("DRY RUN", run.Output);
        Assert.Matches($@"products\s+{dataset.Products.Count}\b", run.Output);
        Assert.Matches($@"orders\s+{dataset.Orders.Count}\b", run.Output);
        Assert.Contains("Nothing changed", run.Output);
        Assert.Equal(before, await _database.RowCountsAsync());
        Assert.Equal(100001, await _database.SequenceValueAsync());

        await using var db = _database.NewContext();
        var result = await _database.NewImporter(db).ImportAsync(dataset, LegacyImportScope.Full, dryRun: true);
        Assert.True(result.DryRun);
        Assert.Equal(dataset.Orders.Count, result.Orders);
        Assert.Equal(before, await _database.RowCountsAsync());
    }

    [Fact]
    public async Task After_a_full_import_the_next_generated_order_number_is_above_every_imported_number()
    {
        var dataset = await LegacyTestTool.LoadDatasetAsync();
        var highest = dataset.Orders.Max(order => long.Parse(order.OrderNumber["LUM-".Length..]));

        await _database.ImportAsync(dataset, LegacyImportScope.Full);

        await using var db = _database.NewContext();
        var next = await new OrderNumberGenerator(db).NextAsync();
        var following = await new OrderNumberGenerator(db).NextAsync();

        Assert.Equal($"LUM-{highest + 1:D6}", next);
        Assert.Equal($"LUM-{highest + 2:D6}", following);
        Assert.DoesNotContain(next, dataset.Orders.Select(order => order.OrderNumber));
    }

    [Fact]
    public async Task The_order_number_sequence_is_never_moved_backwards()
    {
        var dataset = await LegacyTestTool.LoadDatasetAsync();
        await _database.ExecuteAsync("ALTER SEQUENCE OrderNumberSeq RESTART WITH 900000000");

        await using var db = _database.NewContext();
        var result = await _database.NewImporter(db).ImportAsync(dataset, LegacyImportScope.Full);

        Assert.Null(result.OrderNumberSeqRestartedAt);
        Assert.Equal("LUM-900000000", await new OrderNumberGenerator(db).NextAsync());
    }

    [Fact]
    public async Task A_catalog_import_leaves_the_order_number_sequence_alone()
    {
        var dataset = await LegacyTestTool.LoadDatasetAsync();

        await _database.ImportAsync(dataset, LegacyImportScope.Catalog);

        await using var db = _database.NewContext();
        Assert.Equal("LUM-100001", await new OrderNumberGenerator(db).NextAsync());
    }

    private async Task<string> SourceFileAsync(LegacyDataset dataset)
    {
        var path = await LegacyTestTool.WriteSourceAsync(dataset);
        _sourceFiles.Add(path);
        return path;
    }

    private async Task AssertImportFailsAtomicallyAsync(LegacyDataset dataset)
    {
        var before = await _database.RowCountsAsync();
        var sequenceBefore = await _database.SequenceValueAsync();

        await using var db = _database.NewContext();
        await Assert.ThrowsAsync<DbUpdateException>(
            () => _database.NewImporter(db).ImportAsync(dataset, LegacyImportScope.Full));

        Assert.Equal(before, await _database.RowCountsAsync());
        Assert.Equal(sequenceBefore, await _database.SequenceValueAsync());
        Assert.Empty(db.ChangeTracker.Entries());
    }
}
