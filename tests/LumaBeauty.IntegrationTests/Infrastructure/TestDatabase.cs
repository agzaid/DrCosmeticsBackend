using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace LumaBeauty.IntegrationTests.Infrastructure;

/// <summary>
/// The only way test code creates or drops databases. Names must match
/// <c>LumaBeauty_Test_&lt;32 lowercase hex&gt;</c> exactly (the pattern is anchored with <c>\z</c> so a trailing
/// newline cannot sneak through), the server must be local unless explicitly overridden, and the name is
/// always quoted by SQL Server (<c>QUOTENAME</c>) rather than concatenated, so a crafted name cannot widen
/// the statement. No wildcard, <c>LIKE</c>, or application-connection cleanup exists.
/// </summary>
public static class TestDatabase
{
    public const string Prefix = "LumaBeauty_Test_";

    private static readonly Regex DisposableName = new(
        $@"\A{Prefix}[0-9a-f]{{32}}\z", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static string ServerConnectionString { get; } =
        Environment.GetEnvironmentVariable("LUMA_TEST_SQL")
        ?? "Server=localhost;Trusted_Connection=True;TrustServerCertificate=True";

    public static string NewName() => Prefix + Guid.NewGuid().ToString("N");

    public static bool IsDisposable(string? name) => name is not null && DisposableName.IsMatch(name);

    public static void AssertDisposable(string? name)
    {
        if (!IsDisposable(name))
        {
            throw new InvalidOperationException("Refusing to operate on a database that is not a disposable test database.");
        }

        AssertServerAllowed(ServerConnectionString, Environment.GetEnvironmentVariable("LUMA_TEST_ALLOW_REMOTE"));
    }

    /// <summary>
    /// Destructive setup runs only against a local SQL Server. A dedicated remote test server needs the explicit
    /// <c>LUMA_TEST_ALLOW_REMOTE=true</c> opt-in on top of <c>LUMA_TEST_SQL</c>, so pointing the connection at a
    /// shared or production server by accident cannot create or drop anything.
    /// </summary>
    public static void AssertServerAllowed(string serverConnectionString, string? allowRemote)
    {
        var dataSource = new SqlConnectionStringBuilder(serverConnectionString).DataSource;
        if (IsLocalServer(dataSource) || string.Equals(allowRemote, "true", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        throw new InvalidOperationException(
            $"Refusing destructive test setup against '{dataSource}', which is not a local server. " +
            "Set LUMA_TEST_ALLOW_REMOTE=true only for a dedicated, disposable test server.");
    }

    private static bool IsLocalServer(string dataSource)
    {
        var host = dataSource.Trim();
        if (host.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase))
        {
            host = host[4..];
        }

        var port = host.IndexOf(',');
        if (port >= 0)
        {
            host = host[..port];
        }

        var instance = host.IndexOf('\\');
        if (instance >= 0)
        {
            host = host[..instance];
        }

        return host is "." or "(local)" or "localhost" or "127.0.0.1" or "::1"
            || host.StartsWith("(localdb)", StringComparison.OrdinalIgnoreCase)
            || string.Equals(host, Environment.MachineName, StringComparison.OrdinalIgnoreCase);
    }

    public static string ConnectionStringFor(string name)
    {
        AssertDisposable(name);
        return $"{ServerConnectionString};Database={name}";
    }

    public static Task CreateAsync(string name, CancellationToken cancellationToken = default) =>
        CreateAsync(name, "Arabic_100_CI_AI", cancellationToken);

    /// <summary>
    /// A collation other than the application's required one exists only so a test can prove the application
    /// notices a database that was created with the wrong one.
    /// </summary>
    public static async Task CreateAsync(string name, string collation, CancellationToken cancellationToken = default)
    {
        AssertDisposable(name);
        if (!System.Text.RegularExpressions.Regex.IsMatch(collation, @"\A[A-Za-z0-9_]+\z"))
        {
            throw new ArgumentException($"'{collation}' is not a collation name.", nameof(collation));
        }

        await ExecuteAgainstMasterAsync(
            $"DECLARE @sql nvarchar(max) = N'CREATE DATABASE ' + QUOTENAME(@name) + N' COLLATE {collation}'; EXEC (@sql);",
            name,
            cancellationToken);
    }

    public static async Task DropAsync(string name, CancellationToken cancellationToken = default)
    {
        AssertDisposable(name);
        await ExecuteAgainstMasterAsync(
            """
            IF DB_ID(@name) IS NOT NULL
            BEGIN
                DECLARE @sql nvarchar(max) =
                    N'ALTER DATABASE ' + QUOTENAME(@name) + N' SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE ' + QUOTENAME(@name) + N';';
                EXEC (@sql);
            END
            """,
            name,
            cancellationToken);
    }

    public static async Task<bool> ExistsAsync(string name, CancellationToken cancellationToken = default)
    {
        await using var connection = new SqlConnection($"{ServerConnectionString};Database=master");
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT CASE WHEN DB_ID(@name) IS NULL THEN 0 ELSE 1 END";
        command.Parameters.AddWithValue("@name", name);
        return (int)(await command.ExecuteScalarAsync(cancellationToken))! == 1;
    }

    private static async Task ExecuteAgainstMasterAsync(string sql, string name, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection($"{ServerConnectionString};Database=master");
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("@name", name);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
