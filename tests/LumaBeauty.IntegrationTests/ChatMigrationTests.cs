using LumaBeauty.Infrastructure.Persistence;
using LumaBeauty.IntegrationTests.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// The safe-migration proof. The shopping assistant replaces the questionnaire, whose tables (<c>beauty.*</c>) held saved
/// profiles, generated routines with encrypted answers, and order attribution. Its migration is additive: it adds the
/// <c>chat</c> schema and touches nothing else. This test builds a database at the old schema, fills it with customer data,
/// migrates it the way a deployment would, and checks every row is still there — and that going back is equally clean.
/// </summary>
public sealed class ChatMigrationTests
{
    /// <summary>The schema the questionnaire had before the assistant arrived.</summary>
    private const string BeforeTheAssistant = "20261210120000_SeedBeautyQuestionnaire";

    [Fact]
    public async Task Adding_the_assistant_keeps_every_row_of_the_retired_questionnaire_and_can_be_undone()
    {
        var database = TestDatabase.NewName();
        var recommendation = Guid.NewGuid();
        var assistantSession = Guid.NewGuid();

        try
        {
            await TestDatabase.CreateAsync(database);
            await using var context = ContextFor(database);
            var migrator = context.GetService<IMigrator>();

            await migrator.MigrateAsync(BeforeTheAssistant);
            await SeedLegacyDataAsync(database, recommendation, assistantSession);

            // The one foreign key that crosses the schemas keeps behaving as it always did (a product's profile goes with it).
            var cascadeBefore = await ScalarAsync<string>(
                """
                SELECT fk.delete_referential_action_desc
                FROM sys.foreign_keys fk
                WHERE fk.name = 'FK_ProductProfiles_Products_ProductId' AND fk.is_disabled = 0
                """,
                database);
            Assert.Equal("CASCADE", cascadeBefore);

            var before = await SnapshotAsync(database);
            Assert.True(before.Count >= 15, $"The old schema should have its beauty tables; found {before.Count}.");
            Assert.Equal(1, before["beauty.Profiles"].Rows);
            Assert.Equal(1, before["beauty.Recommendations"].Rows);
            Assert.Equal(1, before["beauty.RecommendationItems"].Rows);
            Assert.Equal(1, before["beauty.AssistantSessions"].Rows);
            Assert.Equal(12, before["beauty.Questions"].Rows);

            // ---- The deployment: one additive migration ----
            await migrator.MigrateAsync();

            var after = await SnapshotAsync(database);
            foreach (var (table, snapshot) in before)
            {
                Assert.True(after.ContainsKey(table), $"{table} is gone after the assistant's migration.");
                Assert.Equal(snapshot, after[table]);
            }

            // ... and the new schema is there, separate from the old tables of the same name.
            foreach (var table in new[] { "chat.Sessions", "chat.Recommendations", "chat.Events", "chat.UsageDaily", "chat.Settings" })
            {
                Assert.True(after.ContainsKey(table), $"{table} was not created.");
            }

            Assert.Equal(0, after["chat.Recommendations"].Rows);
            Assert.Equal(0, after["chat.Settings"].Rows);
            Assert.Equal(
                recommendation,
                await ScalarAsync<Guid>(
                    $"SELECT BeautyRecommendationId FROM dbo.Orders WHERE Id = 'legacy-order-1'", database));

            Assert.Equal(
                "CASCADE",
                await ScalarAsync<string>(
                    """
                    SELECT fk.delete_referential_action_desc
                    FROM sys.foreign_keys fk
                    WHERE fk.name = 'FK_ProductProfiles_Products_ProductId' AND fk.is_disabled = 0
                    """,
                    database));

            // ---- Rolling back is the migration's own Down, and removes only what it added ----
            await context.Database.CloseConnectionAsync();
            await migrator.MigrateAsync(BeforeTheAssistant);

            var rolledBack = await SnapshotAsync(database);
            Assert.False(rolledBack.ContainsKey("chat.Sessions"));
            Assert.False(rolledBack.ContainsKey("chat.Settings"));
            foreach (var (table, snapshot) in before)
            {
                Assert.True(rolledBack.ContainsKey(table), $"{table} did not come back.");
                Assert.Equal(snapshot, rolledBack[table]);
            }

            Assert.Equal(
                recommendation,
                await ScalarAsync<Guid>(
                    "SELECT BeautyRecommendationId FROM dbo.Orders WHERE Id = 'legacy-order-1'", database));
        }
        finally
        {
            await TestDatabase.DropAsync(database);
        }
    }

    private static ApplicationDbContext ContextFor(string database) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(TestDatabase.ConnectionStringFor(database))
            .Options);

    /// <summary>The rows a customer left behind under the old assistant: a saved profile, a routine, and an order that credits it.</summary>
    private static async Task SeedLegacyDataAsync(string database, Guid recommendation, Guid assistantSession)
    {
        await ExecuteAsync(
            """
            INSERT INTO beauty.Profiles
                (UserId, Domain, SkinTypeKey, ConcernKeys, Budget, RoutineSize, SensitiveAnswersProtected, ConsentGivenAtUtc, UpdatedAtUtc)
            VALUES ('legacy-user-1', 'skincare', 'oily', 'acne', 300, 2, '{"q1":"oily"}', '2026-12-01T10:00:00', '2026-12-01T10:00:00');

            INSERT INTO beauty.RoutineSteps
                ([Key], [Domain], [NameEn], [NameAr], [Essential], [Morning], [Evening], [Active], [SortOrder], [CreatedAtUtc], [UpdatedAtUtc])
            VALUES ('legacy-cleanser', 'skincare', 'Cleanser', N'غسول', 1, 1, 1, 1, 1, '2026-12-01T10:00:00', '2026-12-01T10:00:00');
            """,
            database);

        await ExecuteAsync(
            """
            INSERT INTO beauty.Recommendations
                (Id, OwnerUserId, GuestSessionId, Domain, SkinTypeKey, ConcernKeys, Budget, RoutineSize, Language,
                 SensitiveAnswersProtected, ResultJson, Saved, CreatedAtUtc, ExpiresAtUtc)
            VALUES (@recommendation, NULL, 'guest-legacy-1', 'skincare', 'oily', 'acne', 300, 1, 'en',
                    '{"q1":"oily","q2":"acne"}', '{"items":[]}', 1, '2026-12-01T10:05:00', '2027-01-01T00:00:00');

            INSERT INTO beauty.RecommendationItems
                ([RecommendationId], [Option], [RoutineStepId], [ProductId], [VariantId], [UnitPrice], [Score], [Owned],
                 [Optional], [SortOrder], [ReasonKeys])
            VALUES (@recommendation, 'Recommended', (SELECT TOP (1) Id FROM beauty.RoutineSteps),
                    'legacy-product-1', 'legacy-product-1-v1', 250, 0.9000, 0, 0, 1, 'fits');

            INSERT INTO beauty.AssistantSessions
                (Id, OwnerUserId, GuestSessionId, Language, StartedAtUtc, CompletedAtUtc, RecommendationId)
            VALUES (@session, NULL, 'guest-legacy-1', 'en', '2026-12-01T10:04:00', '2026-12-01T10:06:00', @recommendation);

            INSERT INTO dbo.Orders
                (Id, OrderNumber, Origin, AddressFullName, AddressMobileNumber, AddressGovernorate, AddressCity,
                 AddressStreetAddress, Subtotal, DiscountAmount, DeliveryFee, Total, Currency, PaymentMethod,
                 PaymentStatus, Status, StockRestored, CreatedAtUtc, UpdatedAtUtc, BeautyRecommendationId)
            VALUES ('legacy-order-1', 'LEG-0001', 'Guest', 'Legacy Customer', '01000000000', 'Cairo', 'Cairo',
                    '1 Legacy Street', 250, 0, 0, 250, 'EGP', 'CashOnDelivery', 'Unpaid', 'Pending', 0,
                    '2026-12-01T10:07:00', '2026-12-01T10:07:00', @recommendation);
            """,
            database,
            ("@recommendation", recommendation),
            ("@session", assistantSession));
    }

    private sealed record TableSnapshot(int Rows, int? Checksum);

    /// <summary>Every table of the old schema by row count and content checksum, plus the assistant's tables.</summary>
    private static async Task<Dictionary<string, TableSnapshot>> SnapshotAsync(string database)
    {
        var tables = new List<(string Schema, string Table)>();
        await using (var connection = new SqlConnection(TestDatabase.ConnectionStringFor(database)))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText =
                """
                SELECT TABLE_SCHEMA, TABLE_NAME FROM INFORMATION_SCHEMA.TABLES
                WHERE TABLE_TYPE = 'BASE TABLE' AND TABLE_SCHEMA IN ('beauty', 'chat')
                ORDER BY TABLE_SCHEMA, TABLE_NAME
                """;
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                tables.Add((reader.GetString(0), reader.GetString(1)));
            }
        }

        var snapshot = new Dictionary<string, TableSnapshot>(StringComparer.Ordinal);
        foreach (var (schema, table) in tables)
        {
            var rows = await ScalarAsync<int>($"SELECT COUNT(*) FROM [{schema}].[{table}]", database);
            var checksum = await ScalarAsync<int?>(
                $"SELECT CHECKSUM_AGG(BINARY_CHECKSUM(*)) FROM [{schema}].[{table}]", database);
            snapshot[$"{schema}.{table}"] = new TableSnapshot(rows, checksum);
        }

        return snapshot;
    }

    private static async Task ExecuteAsync(string sql, string database, params (string Name, object Value)[] arguments)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionStringFor(database));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in arguments)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }

    private static async Task<T> ScalarAsync<T>(string sql, string database)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionStringFor(database));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? default! : (T)Convert.ChangeType(result, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T));
    }
}
