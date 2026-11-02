using Microsoft.Data.SqlClient;

namespace LumaBeauty.IntegrationTests.Infrastructure;

/// <summary>
/// The deployment scripts grant access to a Windows principal, which needs a server login. Tests use the built-in
/// service accounts (they exist on every Windows machine, and no process ever runs as them here): the login is
/// created if missing and dropped again only if this class created it, so a developer's own logins are never touched.
/// Overlapping users share one login through a reference count; acquiring and releasing are serialised so that a
/// second user never sees a login that is still being created.
/// </summary>
public static class WindowsPrincipals
{
    /// <summary>Stands in for the application-pool identity.</summary>
    public const string Runtime = @"NT AUTHORITY\LOCAL SERVICE";

    /// <summary>Stands in for the deployment identity.</summary>
    public const string Deploy = @"NT AUTHORITY\NETWORK SERVICE";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, (int Users, bool CreatedHere)> Held = new();

    public static async Task<IAsyncDisposable> UseAsync(string principal)
    {
        SqlScriptRunner.ValidateName(principal);

        await Gate.WaitAsync();
        try
        {
            Held.TryGetValue(principal, out var current);
            if (current.Users == 0)
            {
                var existed = await LoginExistsAsync(principal);
                if (!existed)
                {
                    await ExecuteAsync($"CREATE LOGIN [{principal}] FROM WINDOWS;");
                }

                current = (0, !existed);
            }

            Held[principal] = (current.Users + 1, current.CreatedHere);
        }
        finally
        {
            Gate.Release();
        }

        return new Lease(principal);
    }

    private sealed class Lease : IAsyncDisposable
    {
        private readonly string _principal;
        private bool _released;

        public Lease(string principal) => _principal = principal;

        public async ValueTask DisposeAsync()
        {
            if (_released)
            {
                return;
            }

            _released = true;

            await Gate.WaitAsync();
            try
            {
                var (users, createdHere) = Held[_principal];
                users--;
                if (users > 0)
                {
                    Held[_principal] = (users, createdHere);
                    return;
                }

                Held.Remove(_principal);
                if (createdHere)
                {
                    await ExecuteAsync($"IF SUSER_ID(N'{_principal}') IS NOT NULL DROP LOGIN [{_principal}];");
                }
            }
            finally
            {
                Gate.Release();
            }
        }
    }

    private static async Task<bool> LoginExistsAsync(string principal)
    {
        await using var connection = new SqlConnection($"{TestDatabase.ServerConnectionString};Database=master");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT CASE WHEN SUSER_ID(@name) IS NULL THEN 0 ELSE 1 END";
        command.Parameters.AddWithValue("@name", principal);
        return (int)(await command.ExecuteScalarAsync())! == 1;
    }

    private static async Task ExecuteAsync(string sql)
    {
        await using var connection = new SqlConnection($"{TestDatabase.ServerConnectionString};Database=master");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}
