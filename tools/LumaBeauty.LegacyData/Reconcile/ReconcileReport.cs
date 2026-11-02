using System.Text.Json;

namespace LumaBeauty.LegacyData.Reconcile;

internal sealed record ReconcileReport(
    string Source,
    string Scope,
    bool IgnoreStock,
    bool Passed,
    IReadOnlyList<CheckResult> Checks,
    IReadOnlyList<TotalLine> Totals,
    IReadOnlyList<string> Accounted)
{
    private const int DifferencesShownPerCheck = 5;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public Task WriteJsonAsync(string path, CancellationToken cancellationToken) =>
        File.WriteAllTextAsync(path, JsonSerializer.Serialize(this, JsonOptions), cancellationToken);

    public void Print(ToolOutput console)
    {
        console.Line();
        console.Line($"{"CHECK",-26} {"RESULT",-6} {"ROWS",5}  FIRST DIFFERENCE");
        foreach (var check in Checks)
        {
            console.Line(
                $"{check.Name,-26} {(check.Passed ? "PASS" : "FAIL"),-6} {check.Rows,5}  {(check.Passed ? string.Empty : check.Differences[0])}");
        }

        foreach (var check in Checks.Where(check => !check.Passed))
        {
            console.Line();
            console.Line($"Differences in {check.Name} ({check.Differences.Count}):");
            foreach (var difference in check.Differences.Take(DifferencesShownPerCheck))
            {
                console.Line($"  - {difference}");
            }

            if (check.Differences.Count > DifferencesShownPerCheck)
            {
                console.Line($"  ... and {check.Differences.Count - DifferencesShownPerCheck} more (use --report for the full list)");
            }
        }

        console.Line();
        console.Line($"{"TOTALS",-42} {"SOURCE",14} {"SQL",14}");
        foreach (var total in Totals)
        {
            console.Line($"{total.Label,-42} {total.Source,14} {total.Sql,14}  {(total.Match ? string.Empty : "<-- DIFFERS")}");
        }

        console.Line();
        foreach (var item in Accounted)
        {
            console.Line($"accounted: {item}");
        }

        console.Line();
        var failed = Checks.Count(check => !check.Passed);
        console.Line(Passed
            ? $"RESULT: PASS ({Checks.Count} checks, 0 differences)"
            : $"RESULT: FAIL ({failed} of {Checks.Count} checks failed)");
    }
}
