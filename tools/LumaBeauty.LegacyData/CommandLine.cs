using LumaBeauty.Infrastructure.Seed;
using Microsoft.Data.SqlClient;

namespace LumaBeauty.LegacyData;

internal enum ToolCommand
{
    Import,
    Reconcile
}

internal sealed record ToolOptions(
    ToolCommand Command,
    string Source,
    string Connection,
    LegacyImportScope Scope,
    bool DryRun,
    bool IgnoreStock,
    string? ReportPath,
    bool AllowExistingUsers);

internal sealed class UsageException : Exception
{
    public UsageException(string message) : base(message)
    {
    }
}

/// <summary>Where the tool is pointed; never includes credentials.</summary>
internal sealed record ConnectionTarget(string Server, string Database)
{
    public override string ToString() => $"{Server} / {Database}";

    public static ConnectionTarget From(string connectionString)
    {
        SqlConnectionStringBuilder builder;
        try
        {
            builder = new SqlConnectionStringBuilder(connectionString);
        }
        catch (ArgumentException exception)
        {
            throw new UsageException($"The connection string is not valid: {exception.Message}");
        }

        if (string.IsNullOrWhiteSpace(builder.InitialCatalog))
        {
            throw new UsageException("The connection string must name the target database (Database=...).");
        }

        return new ConnectionTarget(builder.DataSource, builder.InitialCatalog);
    }
}

internal static class CommandLine
{
    public const string ConnectionVariable = "LUMA_CONNECTION";

    public const string Usage = """
        Usage:
          LumaBeauty.LegacyData import    --source <db.json> --connection "<sql>" [--scope catalog|full] [--dry-run]
          LumaBeauty.LegacyData reconcile --source <db.json> --connection "<sql>" [--scope catalog|full]
                                          [--ignore-stock] [--allow-existing-users] [--report <file.json>]

        --connection may be omitted when the LUMA_CONNECTION environment variable is set.
        --scope defaults to full. Exit codes: 0 success / all checks pass, 1 reconciliation mismatch, 2 usage or other error.
        """;

    public static ToolOptions Parse(IReadOnlyList<string> args, Func<string, string?> getEnvironmentVariable)
    {
        if (args.Count == 0)
        {
            throw new UsageException("A command is required: 'import' or 'reconcile'.");
        }

        var command = args[0] switch
        {
            "import" => ToolCommand.Import,
            "reconcile" => ToolCommand.Reconcile,
            var other => throw new UsageException($"Unknown command '{other}'. Use 'import' or 'reconcile'.")
        };

        string? source = null;
        string? connection = null;
        string? report = null;
        var scope = LegacyImportScope.Full;
        var dryRun = false;
        var ignoreStock = false;
        var allowExistingUsers = false;

        for (var index = 1; index < args.Count; index++)
        {
            switch (args[index])
            {
                case "--source":
                    source = ValueOf(args, ref index);
                    break;
                case "--connection":
                    connection = ValueOf(args, ref index);
                    break;
                case "--scope":
                    scope = ParseScope(ValueOf(args, ref index));
                    break;
                case "--report":
                    report = ValueOf(args, ref index);
                    break;
                case "--dry-run":
                    dryRun = true;
                    break;
                case "--ignore-stock":
                    ignoreStock = true;
                    break;
                case "--allow-existing-users":
                    allowExistingUsers = true;
                    break;
                default:
                    throw new UsageException($"Unknown option '{args[index]}'.");
            }
        }

        if (command == ToolCommand.Import && (report is not null || ignoreStock || allowExistingUsers))
        {
            throw new UsageException("--report, --ignore-stock and --allow-existing-users belong to 'reconcile'.");
        }

        if (command == ToolCommand.Reconcile && dryRun)
        {
            throw new UsageException("--dry-run belongs to 'import'.");
        }

        if (string.IsNullOrWhiteSpace(source))
        {
            throw new UsageException("--source <db.json> is required.");
        }

        connection ??= getEnvironmentVariable(ConnectionVariable);
        if (string.IsNullOrWhiteSpace(connection))
        {
            throw new UsageException($"A connection string is required: --connection \"<sql>\" or the {ConnectionVariable} environment variable.");
        }

        return new ToolOptions(command, source, connection, scope, dryRun, ignoreStock, report, allowExistingUsers);
    }

    private static string ValueOf(IReadOnlyList<string> args, ref int index)
    {
        if (index + 1 >= args.Count)
        {
            throw new UsageException($"Option '{args[index]}' needs a value.");
        }

        return args[++index];
    }

    private static LegacyImportScope ParseScope(string value) => value.ToLowerInvariant() switch
    {
        "catalog" => LegacyImportScope.Catalog,
        "full" => LegacyImportScope.Full,
        _ => throw new UsageException($"Unknown scope '{value}'. Use 'catalog' or 'full'.")
    };
}
