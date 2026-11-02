using Microsoft.Data.SqlClient;

namespace LumaBeauty.IntegrationTests.Infrastructure;

/// <summary>
/// Deterministic contention without sleeps. The gate holds an UPDLOCK on exactly one row from its own
/// connection: readers (shared locks) proceed, but every writer queues behind it. A test starts N concurrent
/// requests, waits until SQL Server itself reports N requests queued behind the gate (a polled condition, not a
/// guess), then releases the gate so all N contend for the row at the same instant. Each start order can be
/// enumerated by waiting for the queued count between launches.
/// Requires VIEW SERVER STATE (sys.dm_exec_requests); this is checked up front and fails loudly.
/// </summary>
public sealed class RowLockGate : IAsyncDisposable
{
    private readonly SqlConnection _gateConnection;
    private readonly SqlConnection _monitorConnection;
    private SqlTransaction? _transaction;

    private RowLockGate(SqlConnection gateConnection, SqlConnection monitorConnection)
    {
        _gateConnection = gateConnection;
        _monitorConnection = monitorConnection;
    }

    public int SessionId { get; private set; }

    public static Task<RowLockGate> HoldVariantAsync(string connectionString, string variantId) =>
        HoldAsync(connectionString, "ProductVariants", "Id", variantId);

    public static Task<RowLockGate> HoldDiscountAsync(string connectionString, string code) =>
        HoldAsync(connectionString, "DiscountCodes", "Code", code);

    public static Task<RowLockGate> HoldOrderAsync(string connectionString, string orderId) =>
        HoldAsync(connectionString, "Orders", "Id", orderId);

    private static async Task<RowLockGate> HoldAsync(
        string connectionString, string table, string keyColumn, string key)
    {
        var gateConnection = new SqlConnection(connectionString);
        var monitorConnection = new SqlConnection(connectionString);
        await gateConnection.OpenAsync();
        await monitorConnection.OpenAsync();

        var gate = new RowLockGate(gateConnection, monitorConnection);

        await using (var permission = monitorConnection.CreateCommand())
        {
            permission.CommandText = "SELECT HAS_PERMS_BY_NAME(NULL, NULL, 'VIEW SERVER STATE')";
            var allowed = Convert.ToInt32(await permission.ExecuteScalarAsync());
            if (allowed != 1)
            {
                await gate.DisposeAsync();
                throw new InvalidOperationException(
                    "RowLockGate needs VIEW SERVER STATE to observe blocked requests. Grant it to the test login.");
            }
        }

        await using (var spid = gateConnection.CreateCommand())
        {
            spid.CommandText = "SELECT @@SPID";
            gate.SessionId = Convert.ToInt32(await spid.ExecuteScalarAsync());
        }

        gate._transaction = (SqlTransaction)await gateConnection.BeginTransactionAsync();
        await using var hold = gateConnection.CreateCommand();
        hold.Transaction = gate._transaction;
        hold.CommandText =
            $"SELECT 1 FROM [{table}] WITH (UPDLOCK, ROWLOCK) WHERE [{keyColumn}] = @key";
        hold.Parameters.AddWithValue("@key", key);
        var locked = await hold.ExecuteScalarAsync();
        if (locked is null)
        {
            await gate.DisposeAsync();
            throw new InvalidOperationException($"Row '{key}' does not exist in {table}.");
        }

        return gate;
    }

    /// <summary>
    /// Waits until at least <paramref name="expected"/> requests are queued behind the gate. SQL Server queues a
    /// shared-lock reader behind an already waiting writer, so such a request reports the waiting writer (not the
    /// gate) as its blocker; the count therefore follows the blocking chain back to the gate.
    /// </summary>
    public async Task WaitForBlockedAsync(int expected, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(30));

        while (true)
        {
            await using var command = _monitorConnection.CreateCommand();
            command.CommandText =
                """
                WITH chain AS (
                    SELECT session_id, blocking_session_id
                    FROM sys.dm_exec_requests
                    WHERE blocking_session_id = @spid
                    UNION ALL
                    SELECT r.session_id, r.blocking_session_id
                    FROM sys.dm_exec_requests r
                    JOIN chain c ON r.blocking_session_id = c.session_id
                )
                SELECT COUNT(DISTINCT session_id) FROM chain OPTION (MAXRECURSION 32)
                """;
            command.Parameters.AddWithValue("@spid", SessionId);
            var observed = Convert.ToInt32(await command.ExecuteScalarAsync());

            if (observed >= expected)
            {
                return;
            }

            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException(
                    $"Expected {expected} requests blocked on the gate but SQL Server reports {observed}.");
            }

            await Task.Delay(5);
        }
    }

    /// <summary>One physical connection of the application under test. Session ids are recycled, connection ids are not.</summary>
    public sealed record BlockedConnection(int SessionId, Guid ConnectionId);

    /// <summary>The connections queued directly behind the gate: the requests a test may sever.</summary>
    public async Task<BlockedConnection[]> BlockedConnectionsAsync()
    {
        await using var command = _monitorConnection.CreateCommand();
        command.CommandText =
            """
            SELECT r.session_id, c.connection_id
            FROM sys.dm_exec_requests AS r
            JOIN sys.dm_exec_connections AS c ON c.session_id = r.session_id
            WHERE r.blocking_session_id = @spid
              AND c.parent_connection_id IS NULL -- the physical connection, not a MARS logical one
            ORDER BY r.session_id
            """;
        command.Parameters.AddWithValue("@spid", SessionId);

        var connections = new List<BlockedConnection>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            connections.Add(new BlockedConnection(Convert.ToInt32(reader.GetValue(0)), reader.GetGuid(1)));
        }

        return connections.ToArray();
    }

    /// <summary>
    /// Severs a connection the way a network or server fault would: SQL Server rolls its open transaction back and
    /// the client sees a broken connection. Needs ALTER ANY CONNECTION (a sysadmin has it).
    /// </summary>
    public async Task KillAsync(BlockedConnection connection)
    {
        await using var command = _monitorConnection.CreateCommand();
        // KILL does not take parameters; the id is an int we just read from the server.
        command.CommandText = $"KILL {connection.SessionId}";
        await command.ExecuteNonQueryAsync();
    }

    public async Task<bool> ConnectionExistsAsync(Guid connectionId)
    {
        await using var command = _monitorConnection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sys.dm_exec_connections WHERE connection_id = @id";
        command.Parameters.AddWithValue("@id", connectionId);
        return Convert.ToInt32(await command.ExecuteScalarAsync()) > 0;
    }

    public async Task ReleaseAsync()
    {
        if (_transaction is not null)
        {
            await _transaction.CommitAsync();
            await _transaction.DisposeAsync();
            _transaction = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_transaction is not null)
        {
            try
            {
                await _transaction.RollbackAsync();
            }
            catch (InvalidOperationException)
            {
                // Already completed.
            }

            await _transaction.DisposeAsync();
            _transaction = null;
        }

        await _gateConnection.DisposeAsync();
        await _monitorConnection.DisposeAsync();
    }
}
