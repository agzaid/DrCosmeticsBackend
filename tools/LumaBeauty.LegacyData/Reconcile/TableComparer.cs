namespace LumaBeauty.LegacyData.Reconcile;

internal sealed record CheckResult(string Name, bool Passed, int Rows, IReadOnlyList<string> Differences);

internal static class TableComparer
{
    /// <summary>
    /// Every expected row must exist in SQL with every expected column equal, and SQL must not hold rows the
    /// source does not contain. Columns the source says nothing about (generated timestamps, row versions) are
    /// simply not part of the expected row.
    /// </summary>
    public static CheckResult Compare(RowSet expected, RowSet actual)
    {
        var name = expected.Name;
        var differences = new List<string>();

        foreach (var key in expected.DuplicateKeys)
        {
            differences.Add($"{name}[{key}]: the source contains this key more than once");
        }

        foreach (var key in expected.Keys)
        {
            var expectedRow = expected.Find(key)!;
            var actualRow = actual.Find(key);
            if (actualRow is null)
            {
                differences.Add($"{name}[{key}]: missing in SQL");
                continue;
            }

            foreach (var (column, expectedValue) in expectedRow.Fields)
            {
                actualRow.TryGet(column, out var actualValue);
                if (!Equivalent(expectedValue, actualValue))
                {
                    differences.Add(
                        $"{name}[{key}].{column}: source {Row.Show(expectedValue)} but SQL has {Row.Show(actualValue)}");
                }
            }
        }

        foreach (var key in actual.Keys)
        {
            if (expected.Find(key) is null)
            {
                differences.Add($"{name}[{key}]: extra row in SQL that the source does not contain");
            }
        }

        return new CheckResult(name, differences.Count == 0, expected.Count, differences);
    }

    private static bool Equivalent(object? expected, object? actual) => (expected, actual) switch
    {
        (null, null) => true,
        (null, _) or (_, null) => false,
        (string left, string right) => string.Equals(left, right, StringComparison.Ordinal),
        (DateTime left, DateTime right) => left.Ticks == right.Ticks,
        (bool left, bool right) => left == right,
        _ when IsNumber(expected) && IsNumber(actual) => Convert.ToDecimal(expected) == Convert.ToDecimal(actual),
        _ => false
    };

    private static bool IsNumber(object? value) => value is decimal or int or long;
}
