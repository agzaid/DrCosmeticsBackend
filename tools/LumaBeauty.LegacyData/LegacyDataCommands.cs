using LumaBeauty.Infrastructure.Seed;
using LumaBeauty.LegacyData.Reconcile;

namespace LumaBeauty.LegacyData;

/// <summary>
/// The testable command layer behind <c>import</c> and <c>reconcile</c>. Output goes only to the supplied
/// writers (credentials masked) and the result is the process exit code.
/// </summary>
public static class LegacyDataCommands
{
    /// <summary>Import done / every reconciliation check passed.</summary>
    public const int Success = 0;

    /// <summary>Reconciliation ran and found at least one difference.</summary>
    public const int Mismatch = 1;

    /// <summary>Usage error, unreadable source, unreachable database, refused or failed import.</summary>
    public const int Failure = 2;

    public static async Task<int> RunAsync(
        IReadOnlyList<string> args,
        TextWriter output,
        TextWriter error,
        Func<string, string?> getEnvironmentVariable,
        CancellationToken cancellationToken = default)
    {
        var console = new ToolOutput(output, error);
        try
        {
            if (args is ["--help"] or ["-h"] or ["help"])
            {
                console.Line(CommandLine.Usage);
                return Success;
            }

            var options = CommandLine.Parse(args, getEnvironmentVariable);
            console.Learn(options.Connection);
            var target = ConnectionTarget.From(options.Connection);

            return options.Command switch
            {
                ToolCommand.Import => await ImportCommand.RunAsync(options, target, console, cancellationToken),
                _ => await ReconcileCommand.RunAsync(options, target, console, cancellationToken)
            };
        }
        catch (UsageException exception)
        {
            console.Error(exception.Message);
            console.Error(CommandLine.Usage);
            return Failure;
        }
        catch (OperationCanceledException)
        {
            console.Error("Cancelled.");
            return Failure;
        }
        catch (Exception exception)
        {
            console.Error(Describe(exception));
            return Failure;
        }
    }

    private static string Describe(Exception exception)
    {
        if (exception is LegacyImportRefusedException)
        {
            return exception.Message;
        }

        var lines = new List<string> { $"Failed: {exception.Message}" };
        for (var inner = exception.InnerException; inner is not null; inner = inner.InnerException)
        {
            lines.Add($"  caused by: {inner.Message}");
        }

        return string.Join(Environment.NewLine, lines);
    }
}
