using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace LumaBeauty.IntegrationTests.Infrastructure;

/// <summary>
/// Release gate: with <c>LUMA_TEST_RUNTIME_GRANT=true</c> the whole suite runs with the application's database
/// connections impersonating a user that holds exactly what <c>db/grant-runtime-access.sql</c> grants (the fixture
/// applies that script). Any statement the application needs beyond that grant fails the test that issued it.
/// Inert until <see cref="User"/> is set, so migration and seeding at start-up still run with full rights, as in a deployment.
/// </summary>
public sealed class RuntimeGrantInterceptor : DbConnectionInterceptor
{
    public static bool Requested =>
        string.Equals(Environment.GetEnvironmentVariable("LUMA_TEST_RUNTIME_GRANT"), "true", StringComparison.OrdinalIgnoreCase);

    public volatile string? User;

    public override async Task ConnectionOpenedAsync(
        DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        if (User is { } user)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = Impersonate(user);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        if (User is { } user)
        {
            using var command = connection.CreateCommand();
            command.CommandText = Impersonate(user);
            command.ExecuteNonQuery();
        }
    }

    public override async ValueTask<InterceptionResult> ConnectionClosingAsync(
        DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
    {
        if (User is not null)
        {
            try
            {
                await using var command = connection.CreateCommand();
                command.CommandText = "IF SUSER_SNAME() <> ORIGINAL_LOGIN() REVERT;";
                await command.ExecuteNonQueryAsync();
            }
            catch (DbException)
            {
                // The connection is already unusable (a killed session); closing it is all that is left to do.
            }
        }

        return result;
    }

    public override InterceptionResult ConnectionClosing(
        DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
    {
        if (User is not null)
        {
            try
            {
                using var command = connection.CreateCommand();
                command.CommandText = "IF SUSER_SNAME() <> ORIGINAL_LOGIN() REVERT;";
                command.ExecuteNonQuery();
            }
            catch (DbException)
            {
                // The connection is already unusable (a killed session); closing it is all that is left to do.
            }
        }

        return result;
    }

    // Never stacks a second impersonation on a pooled connection that kept the first.
    private static string Impersonate(string user)
    {
        SqlScriptRunner.ValidateName(user);
        return $"IF SUSER_SNAME() = ORIGINAL_LOGIN() EXECUTE AS USER = N'{user}';";
    }
}
