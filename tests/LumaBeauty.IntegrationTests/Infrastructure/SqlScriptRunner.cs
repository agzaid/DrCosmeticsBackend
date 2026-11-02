using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace LumaBeauty.IntegrationTests.Infrastructure;

/// <summary>A script batch failed; says which one, because the SQL error alone rarely does.</summary>
public sealed class SqlScriptException : Exception
{
    public SqlScriptException(string fileName, int batchNumber, string batch, SqlException inner)
        : base(
            $"{fileName}, batch {batchNumber} failed: {inner.Message} The batch began: {Excerpt(batch)}",
            inner)
    {
    }

    public SqlException Sql => (SqlException)InnerException!;

    private static string Excerpt(string batch) =>
        string.Join(" ", batch.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Trim()))[..Math.Min(240, batch.Length)];
}

/// <summary>
/// Runs one of the repository's SQL scripts the way <c>sqlcmd</c> does: <c>$(Variable)</c> substitution, batches
/// separated by <c>GO</c> lines, <c>:on error exit</c> honoured by stopping at the first failing batch, and a session
/// that starts with sqlcmd's default <c>QUOTED_IDENTIFIER OFF</c> (the scripts must set what they need).
/// The deployment scripts are artifacts in their own right; tests execute the files, not copies of their content.
/// </summary>
public static class SqlScriptRunner
{
    public static string ScriptPath(string fileName) => Path.Combine(AppContext.BaseDirectory, "db", fileName);

    /// <param name="executeAsUser">
    /// Runs every batch as this database user (<c>EXECUTE AS USER</c>), so the script is subject to that user's
    /// permissions instead of the test login's. The user must exist in the connection's database.
    /// </param>
    public static async Task<IReadOnlyList<string>> RunAsync(
        string connectionString,
        string fileName,
        IReadOnlyDictionary<string, string>? variables = null,
        string? executeAsUser = null)
    {
        var text = await File.ReadAllTextAsync(ScriptPath(fileName));
        text = Substitute(text, variables ?? new Dictionary<string, string>(), fileName);

        var messages = new List<string>();
        await using var connection = new SqlConnection(connectionString);
        // PRINT output can arrive several lines to an event; keep one entry per message.
        connection.InfoMessage += (_, e) => messages.AddRange(e.Errors.Cast<SqlError>().Select(error => error.Message));
        await connection.OpenAsync();

        await ExecuteAsync(connection, "SET QUOTED_IDENTIFIER OFF; SET ANSI_NULLS ON;");

        if (executeAsUser is not null)
        {
            ValidateName(executeAsUser);
            await ExecuteAsync(connection, $"EXECUTE AS USER = N'{executeAsUser}';");
        }

        try
        {
            var batch = new StringBuilder();
            var number = 0;
            foreach (var line in text.Split('\n'))
            {
                var trimmed = line.Trim();
                if (trimmed.Equals("GO", StringComparison.OrdinalIgnoreCase))
                {
                    await ExecuteAsync(connection, batch.ToString(), fileName, ++number);
                    batch.Clear();
                }
                else if (trimmed.StartsWith(":on error", StringComparison.OrdinalIgnoreCase))
                {
                    // Every failing batch throws, which already stops the run.
                }
                else
                {
                    batch.AppendLine(line.TrimEnd('\r'));
                }
            }

            await ExecuteAsync(connection, batch.ToString(), fileName, ++number);
            return messages;
        }
        finally
        {
            // A pooled connection that is closed while impersonating cannot be reset: the next user of it fails
            // with "the session is in the kill state". Revert, or throw the connection away.
            if (executeAsUser is not null)
            {
                try
                {
                    await ExecuteAsync(connection, "IF SUSER_SNAME() <> ORIGINAL_LOGIN() REVERT;");
                }
                catch (Exception)
                {
                    SqlConnection.ClearPool(connection);
                }
            }
        }
    }

    private static string Substitute(string text, IReadOnlyDictionary<string, string> variables, string fileName)
    {
        foreach (var (name, value) in variables)
        {
            text = text.Replace($"$({name})", value, StringComparison.Ordinal);
        }

        var unresolved = Regex.Match(text, @"\$\((?<name>[A-Za-z_][A-Za-z0-9_]*)\)");
        if (unresolved.Success)
        {
            throw new InvalidOperationException(
                $"{fileName} needs the scripting variable '{unresolved.Groups["name"].Value}' (sqlcmd -v).");
        }

        return text;
    }

    /// <summary>Names reach the statement text (KILL/EXECUTE AS cannot be parameterised): refuse anything odd.</summary>
    public static void ValidateName(string name)
    {
        if (!Regex.IsMatch(name, @"\A[A-Za-z0-9_ \\$.-]+\z"))
        {
            throw new ArgumentException($"'{name}' is not an acceptable principal name.", nameof(name));
        }
    }

    private static async Task ExecuteAsync(SqlConnection connection, string sql, string fileName = "(setup)", int number = 0)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            return;
        }

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 120;
        try
        {
            await command.ExecuteNonQueryAsync();
        }
        catch (SqlException failure)
        {
            throw new SqlScriptException(fileName, number, sql, failure);
        }
    }
}
