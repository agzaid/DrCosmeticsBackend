using LumaBeauty.Infrastructure.Persistence;
using LumaBeauty.IntegrationTests.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// The idempotent schema script is what a deployment actually runs, through a different path from the
/// <c>MigrateAsync</c> the other tests use. It once failed on sqlcmd's default session options and once on a
/// statement that referenced a column added earlier in the same batch; neither showed in any other test.
/// </summary>
public sealed class DeploymentScriptTests
{
    [Fact]
    public async Task The_committed_script_builds_the_migrated_schema_from_an_empty_database_and_can_run_again()
    {
        var scripted = TestDatabase.NewName();
        var migrated = TestDatabase.NewName();
        await TestDatabase.CreateAsync(scripted);
        await TestDatabase.CreateAsync(migrated);

        try
        {
            // sqlcmd's session starts with QUOTED_IDENTIFIER OFF; the script's own header must put that right.
            await SqlScriptRunner.RunAsync(TestDatabase.ConnectionStringFor(scripted), "LumaBeauty.sql");
            var afterFirstRun = await DescribeSchemaAsync(scripted);

            await SqlScriptRunner.RunAsync(TestDatabase.ConnectionStringFor(scripted), "LumaBeauty.sql");
            Assert.Equal(afterFirstRun, await DescribeSchemaAsync(scripted));

            await using (var context = new ApplicationDbContext(
                new DbContextOptionsBuilder<ApplicationDbContext>()
                    .UseSqlServer(TestDatabase.ConnectionStringFor(migrated))
                    .Options))
            {
                await context.Database.MigrateAsync();

                // Every migration compiled into the application is in the script, in order.
                var history = afterFirstRun.Where(line => line.StartsWith("migration|")).Select(line => line[10..]);
                Assert.Equal(context.Database.GetMigrations(), history);
            }

            Assert.Equal(await DescribeSchemaAsync(migrated), afterFirstRun);
        }
        finally
        {
            await TestDatabase.DropAsync(scripted);
            await TestDatabase.DropAsync(migrated);
        }
    }

    [Fact]
    public async Task The_provisioning_and_grant_scripts_give_each_identity_exactly_its_role()
    {
        var name = TestDatabase.NewName();
        await using var deployLogin = await WindowsPrincipals.UseAsync(WindowsPrincipals.Deploy);
        await using var runtimeLogin = await WindowsPrincipals.UseAsync(WindowsPrincipals.Runtime);
        var connection = TestDatabase.ConnectionStringFor(name);

        try
        {
            // The documented order. provision.sql is not used here: the test database is created by the harness
            // with the same collation; the scripts below are the ones a deployment runs.
            await TestDatabase.CreateAsync(name);

            await SqlScriptRunner.RunAsync(connection, "grant-deploy-access.sql", Variables(name, deploy: WindowsPrincipals.Deploy));

            // The schema is applied AS the deployment identity: its role must be enough for every statement.
            await SqlScriptRunner.RunAsync(connection, "LumaBeauty.sql", executeAsUser: WindowsPrincipals.Deploy);

            await SqlScriptRunner.RunAsync(connection, "grant-runtime-access.sql", Variables(name, app: WindowsPrincipals.Runtime));

            var messages = await SqlScriptRunner.RunAsync(
                connection, "verify-runtime-permissions.sql", Variables(name, app: WindowsPrincipals.Runtime));
            // The probes show the runtime identity can read, write and take order numbers, and that creating,
            // altering, dropping and truncating are refused.
            Assert.Contains(messages, message => message.Contains("All permission probes behaved as expected"));
            Assert.Contains(messages, message => message.StartsWith("PASS  denied:  create a table", StringComparison.Ordinal));
            Assert.Contains(messages, message => message.StartsWith("PASS  allowed: take the next order number", StringComparison.Ordinal));
            // The records of uploaded files live in their own schema: the runtime identity works with their rows, but
            // may not add anything to that schema (only the deployment identity creates objects).
            foreach (var allowed in new[] { "read file records", "insert file records", "delete file records" })
            {
                Assert.Contains(messages, message => message.StartsWith($"PASS  allowed: {allowed}", StringComparison.Ordinal));
            }

            Assert.Contains(messages, message => message.StartsWith("PASS  denied:  create a table in the document schema", StringComparison.Ordinal));
            Assert.DoesNotContain(messages, message => message.StartsWith("FAIL", StringComparison.Ordinal));

            // Running the grant scripts again changes nothing and fails nothing.
            await SqlScriptRunner.RunAsync(connection, "grant-deploy-access.sql", Variables(name, deploy: WindowsPrincipals.Deploy));
            await SqlScriptRunner.RunAsync(connection, "grant-runtime-access.sql", Variables(name, app: WindowsPrincipals.Runtime));
        }
        finally
        {
            await TestDatabase.DropAsync(name);
        }
    }

    [Fact]
    public async Task Provisioning_refuses_an_existing_database_with_another_collation_and_leaves_a_correct_one_alone()
    {
        var wrong = TestDatabase.NewName();
        var right = TestDatabase.NewName();
        var master = $"{TestDatabase.ServerConnectionString};Database=master";

        try
        {
            await TestDatabase.CreateAsync(wrong, "Latin1_General_100_CI_AS");
            var refused = await Assert.ThrowsAsync<SqlScriptException>(() =>
                SqlScriptRunner.RunAsync(master, "provision.sql", Variables(wrong, recovery: "SIMPLE")));
            Assert.Contains("Arabic_100_CI_AI", refused.Sql.Message);

            // A new database is created with the right collation; running it again is harmless.
            await SqlScriptRunner.RunAsync(master, "provision.sql", Variables(right, recovery: "SIMPLE"));
            await SqlScriptRunner.RunAsync(master, "provision.sql", Variables(right, recovery: "SIMPLE"));
            await using var context = new ApplicationDbContext(
                new DbContextOptionsBuilder<ApplicationDbContext>()
                    .UseSqlServer(TestDatabase.ConnectionStringFor(right))
                    .Options);
            Assert.Equal(DatabaseCollation.Required, await DatabaseCollation.ReadAsync(context.Database));
        }
        finally
        {
            await TestDatabase.DropAsync(wrong);
            await TestDatabase.DropAsync(right);
        }
    }

    private static Dictionary<string, string> Variables(
        string database, string? deploy = null, string? app = null, string? recovery = null)
    {
        var variables = new Dictionary<string, string> { ["DatabaseName"] = database };
        if (deploy is not null) variables["DeployPrincipal"] = deploy;
        if (app is not null) variables["AppPrincipal"] = app;
        if (recovery is not null) variables["RecoveryModel"] = recovery;
        return variables;
    }

    /// <summary>Everything about the schema that matters, as comparable lines (system-generated names excluded).</summary>
    private static async Task<List<string>> DescribeSchemaAsync(string database)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionStringFor(database));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT 'column|' COLLATE DATABASE_DEFAULT + t.name + '.' + c.name + '|' + ty.name + '(' + CAST(c.max_length AS varchar(10)) + ','
                   + CAST(c.precision AS varchar(10)) + ',' + CAST(c.scale AS varchar(10)) + ')|'
                   + CASE c.is_nullable WHEN 1 THEN 'null' ELSE 'not null' END + '|' + COALESCE(c.collation_name, '')
                   + '|' + COALESCE(dc.definition, '') + '|' + CASE c.is_identity WHEN 1 THEN 'identity' ELSE '' END
            FROM sys.columns AS c
            JOIN sys.tables AS t ON t.object_id = c.object_id
            JOIN sys.types AS ty ON ty.user_type_id = c.user_type_id
            LEFT JOIN sys.default_constraints AS dc ON dc.parent_object_id = c.object_id AND dc.parent_column_id = c.column_id
            WHERE t.is_ms_shipped = 0
            UNION ALL
            SELECT 'index|' COLLATE DATABASE_DEFAULT + t.name + '.' + i.name + '|' + CASE i.is_unique WHEN 1 THEN 'unique' ELSE 'plain' END + '|'
                   + i.type_desc + '|' + COALESCE(i.filter_definition, '') + '|'
                   + (SELECT STRING_AGG(col.name, ',') WITHIN GROUP (ORDER BY ic.key_ordinal)
                      FROM sys.index_columns AS ic
                      JOIN sys.columns AS col ON col.object_id = ic.object_id AND col.column_id = ic.column_id
                      WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 0)
            FROM sys.indexes AS i
            JOIN sys.tables AS t ON t.object_id = i.object_id
            WHERE t.is_ms_shipped = 0 AND i.name IS NOT NULL
            UNION ALL
            SELECT 'check|' COLLATE DATABASE_DEFAULT + t.name + '.' + cc.name + '|' + cc.definition
            FROM sys.check_constraints AS cc JOIN sys.tables AS t ON t.object_id = cc.parent_object_id
            UNION ALL
            SELECT 'foreign key|' COLLATE DATABASE_DEFAULT + t.name + '.' + fk.name + '->' + rt.name + '|' + fk.delete_referential_action_desc
            FROM sys.foreign_keys AS fk
            JOIN sys.tables AS t ON t.object_id = fk.parent_object_id
            JOIN sys.tables AS rt ON rt.object_id = fk.referenced_object_id
            UNION ALL
            SELECT 'sequence|' COLLATE DATABASE_DEFAULT + name + '|' + CAST(start_value AS varchar(30)) + '|' + CAST(increment AS varchar(30))
            FROM sys.sequences
            UNION ALL
            SELECT 'migration|' COLLATE DATABASE_DEFAULT + MigrationId FROM __EFMigrationsHistory
            """;

        var lines = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            lines.Add(reader.GetString(0));
        }

        // Migration ids are compared in order; everything else is a set.
        var migrations = lines.Where(line => line.StartsWith("migration|")).Order(StringComparer.Ordinal).ToList();
        var rest = lines.Where(line => !line.StartsWith("migration|")).Order(StringComparer.Ordinal).ToList();
        return [.. rest, .. migrations];
    }
}
