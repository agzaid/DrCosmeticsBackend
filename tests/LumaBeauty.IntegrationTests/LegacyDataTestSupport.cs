using System.Text.Json;
using LumaBeauty.Infrastructure.Persistence;
using LumaBeauty.Infrastructure.Seed;
using LumaBeauty.IntegrationTests.Infrastructure;
using LumaBeauty.LegacyData;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// One disposable, fully migrated database per test class (name guarded by <see cref="TestDatabase"/>). Tests
/// start from an emptied database; <see cref="ResetAsync"/> deletes every row and restarts the order sequence.
/// </summary>
public sealed class LegacyDatabaseFixture : IAsyncLifetime
{
    // Child tables first. Everything the legacy tests can write is listed here.
    private static readonly string[] TablesInDeleteOrder =
    [
        "OrderStatusHistory", "OrderItems", "DiscountRedemptions", "Orders", "WishlistItems", "ProductImages",
        "ProductVariants", "Products", "PromotionalBanners", "DiscountCodes", "Brands", "Categories",
        "AspNetUsers"
    ];

    public string DatabaseName { get; } = TestDatabase.NewName();

    public string ConnectionString => TestDatabase.ConnectionStringFor(DatabaseName);

    public async Task InitializeAsync()
    {
        await TestDatabase.CreateAsync(DatabaseName);
        await using var db = NewContext();
        await db.Database.MigrateAsync();
    }

    public Task DisposeAsync() => TestDatabase.DropAsync(DatabaseName);

    /// <summary>A context shaped like the application's: SQL Server with the retrying execution strategy.</summary>
    public ApplicationDbContext NewContext() => new(
        new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(ConnectionString, sql => sql.EnableRetryOnFailure(3, TimeSpan.FromMilliseconds(250), null))
            .Options);

    public LegacyDataImporter NewImporter(ApplicationDbContext db) => new(db, NullLogger.Instance);

    public async Task ResetAsync()
    {
        foreach (var table in TablesInDeleteOrder)
        {
            await ExecuteAsync($"DELETE FROM [{table}]");
        }

        await ExecuteAsync("ALTER SEQUENCE OrderNumberSeq RESTART WITH 100001");
    }

    public async Task ImportAsync(LegacyDataset dataset, LegacyImportScope scope)
    {
        await using var db = NewContext();
        await NewImporter(db).ImportAsync(dataset, scope);
    }

    public async Task<int> ExecuteAsync(string sql)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        return await command.ExecuteNonQueryAsync();
    }

    public async Task<T> ScalarAsync<T>(string sql)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    public Task<long> SequenceValueAsync() =>
        ScalarAsync<long>("SELECT CAST(current_value AS bigint) FROM sys.sequences WHERE name = N'OrderNumberSeq'");

    /// <summary>
    /// Row count of every user table, for "the database is exactly as it was" assertions. A table in <c>dbo</c> is keyed
    /// by its name, a table in another schema (<c>document.Files</c>) by schema and name.
    /// </summary>
    public async Task<SortedDictionary<string, long>> RowCountsAsync()
    {
        var tables = new List<(string Schema, string Name)>();
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using (var list = new SqlCommand(
            "SELECT SCHEMA_NAME(schema_id), name FROM sys.tables ORDER BY SCHEMA_NAME(schema_id), name", connection))
        await using (var reader = await list.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                tables.Add((reader.GetString(0), reader.GetString(1)));
            }
        }

        var counts = new SortedDictionary<string, long>(StringComparer.Ordinal);
        foreach (var (schema, name) in tables)
        {
            await using var count = new SqlCommand(
                $"SELECT COUNT_BIG(*) FROM {QuoteName(schema)}.{QuoteName(name)}", connection);
            counts[schema == "dbo" ? name : $"{schema}.{name}"] = (long)(await count.ExecuteScalarAsync())!;
        }

        return counts;
    }

    private static string QuoteName(string identifier) => "[" + identifier.Replace("]", "]]", StringComparison.Ordinal) + "]";
}

public sealed record ToolRun(int ExitCode, string Output, string Error)
{
    public string All => Output + Error;
}

/// <summary>Builds the dataset from the embedded snapshots (never from data/db.json) and drives the command layer.</summary>
public static class LegacyTestTool
{
    private static readonly JsonSerializerOptions SourceJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>Embedded catalog + orders, plus the two prototype user profiles and the idempotency record.</summary>
    public static async Task<LegacyDataset> LoadDatasetAsync()
    {
        var dataset = await DevDataSeeder.LoadEmbeddedDatasetAsync();
        dataset.Users.Add(new LegacyUser { Id = "user-admin", Email = "admin@lumabeauty.com", Role = "admin" });
        dataset.Users.Add(new LegacyUser { Id = "user-customer", Email = "sarah@example.com", Role = "customer" });
        dataset.IdempotencyKeys["idemp_1"] = new LegacyIdempotencyRecord { OrderId = "ord-1793405636807-335295" };
        return dataset;
    }

    /// <summary>Writes the dataset as a <c>db.json</c>-shaped file the tool can read.</summary>
    public static async Task<string> WriteSourceAsync(LegacyDataset dataset)
    {
        var directory = Path.Combine(Path.GetTempPath(), "luma-legacy-tests");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(dataset, SourceJson));
        return path;
    }

    public static async Task<ToolRun> RunAsync(
        IReadOnlyList<string> args, IReadOnlyDictionary<string, string>? environment = null)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = await LegacyDataCommands.RunAsync(
            args, output, error, name => environment is not null && environment.TryGetValue(name, out var value) ? value : null);
        return new ToolRun(exitCode, output.ToString(), error.ToString());
    }
}
