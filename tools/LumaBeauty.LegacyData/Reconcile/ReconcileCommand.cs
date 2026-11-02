using LumaBeauty.Infrastructure.Seed;
using Microsoft.Data.SqlClient;

namespace LumaBeauty.LegacyData.Reconcile;

/// <summary>
/// Independent proof that SQL Server equals the source document. It never calls the importer: expected values
/// come from <see cref="ExpectedState"/> (raw source plus the documented normalisation) and actual values from
/// <see cref="SqlState"/> (plain SQL), and the two are compared field by field.
/// </summary>
internal static class ReconcileCommand
{
    public static async Task<int> RunAsync(
        ToolOptions options, ConnectionTarget target, ToolOutput console, CancellationToken cancellationToken)
    {
        var source = await LegacyDataset.ReadFileAsync(options.Source, cancellationToken);
        var includeOrders = options.Scope == LegacyImportScope.Full;
        var scope = options.Scope.ToString().ToLowerInvariant();

        console.Line($"Reconciliation: scope {scope}{(options.IgnoreStock ? ", stock ignored" : string.Empty)}");
        console.Line($"  source: {options.Source}");
        console.Line($"  target: {target}");

        var expected = ExpectedState.Build(source, includeOrders, options.IgnoreStock);

        await using var connection = new SqlConnection(options.Connection);
        await connection.OpenAsync(cancellationToken);
        var actual = await SqlState.ReadAsync(connection, includeOrders, cancellationToken);

        var checks = new List<CheckResult>
        {
            new(
                "source values",
                expected.SourceProblems.Count == 0,
                source.Products.Count + source.DiscountCodes.Count + (includeOrders ? source.Orders.Count : 0),
                expected.SourceProblems),
            TableComparer.Compare(expected.Categories, actual.Categories),
            TableComparer.Compare(expected.Brands, actual.Brands),
            TableComparer.Compare(expected.Banners, actual.Banners),
            TableComparer.Compare(expected.Coupons, actual.Coupons),
            TableComparer.Compare(expected.Products, actual.Products),
            TableComparer.Compare(expected.ProductImages, actual.ProductImages),
            TableComparer.Compare(expected.SkinTypes, actual.SkinTypes),
            TableComparer.Compare(expected.Variants, actual.Variants)
        };

        if (includeOrders)
        {
            checks.Add(TableComparer.Compare(expected.Orders, actual.Orders));
            checks.Add(TableComparer.Compare(expected.OrderItems, actual.OrderItems));
            checks.Add(TableComparer.Compare(expected.OrderHistory, actual.OrderHistory));
            checks.Add(OrderArithmetic(source, actual.Orders));
            checks.Add(await OrderNumberSequenceAsync(connection, expected, cancellationToken));
        }

        var totals = Totals.Join(
            Totals.FromSource(source, expected, includeOrders),
            await Totals.FromSqlAsync(connection, includeOrders, cancellationToken),
            options.IgnoreStock);
        var mismatchedTotals = totals
            .Where(total => !total.Match)
            .Select(total => $"{total.Label}: source {total.Source} but SQL has {total.Sql}")
            .ToList();
        checks.Add(new CheckResult("control totals", mismatchedTotals.Count == 0, totals.Count, mismatchedTotals));

        checks.Add(await IdentityAccountsAsync(connection, source, options.AllowExistingUsers, cancellationToken));

        var report = new ReconcileReport(
            options.Source,
            scope,
            options.IgnoreStock,
            checks.All(check => check.Passed),
            checks,
            totals,
            Accounted(source));

        report.Print(console);
        if (options.ReportPath is not null)
        {
            await report.WriteJsonAsync(options.ReportPath, cancellationToken);
            console.Line($"Report written to {options.ReportPath}");
        }

        return report.Passed ? LegacyDataCommands.Success : LegacyDataCommands.Mismatch;
    }

    /// <summary>Total = Subtotal - Discount + Fee must hold in the source and in every SQL order row.</summary>
    private static CheckResult OrderArithmetic(LegacyDataset source, RowSet sqlOrders)
    {
        var differences = new List<string>();
        foreach (var order in source.Orders)
        {
            if (order.Total != order.Subtotal - order.DiscountAmount + order.DeliveryFee)
            {
                differences.Add(
                    $"orders[{order.Id}]: source total {order.Total} != subtotal {order.Subtotal} - discount {order.DiscountAmount} + fee {order.DeliveryFee}");
            }
        }

        foreach (var key in sqlOrders.Keys)
        {
            var row = sqlOrders.Find(key)!;
            row.TryGet("Total", out var total);
            row.TryGet("Subtotal", out var subtotal);
            row.TryGet("DiscountAmount", out var discount);
            row.TryGet("DeliveryFee", out var fee);
            if ((decimal)total! != (decimal)subtotal! - (decimal)discount! + (decimal)fee!)
            {
                differences.Add(
                    $"orders[{key}]: SQL total {total} != subtotal {subtotal} - discount {discount} + fee {fee}");
            }
        }

        return new CheckResult("order arithmetic", differences.Count == 0, source.Orders.Count + sqlOrders.Count, differences);
    }

    private static async Task<CheckResult> OrderNumberSequenceAsync(
        SqlConnection connection, ExpectedState expected, CancellationToken cancellationToken)
    {
        var current = await SqlState.ReadOrderNumberSequenceAsync(connection, cancellationToken);
        var differences = new List<string>();
        if (current <= expected.HighestOrderNumber)
        {
            differences.Add(
                $"OrderNumberSeq is at {current}, not above the highest imported order number {expected.HighestOrderNumber}; a generated number could collide with an imported one");
        }

        return new CheckResult("order number sequence", differences.Count == 0, 1, differences);
    }

    /// <summary>Profiles are not imported, so no login may already carry a source user id (unless explicitly allowed).</summary>
    private static async Task<CheckResult> IdentityAccountsAsync(
        SqlConnection connection, LegacyDataset source, bool allowExisting, CancellationToken cancellationToken)
    {
        var differences = new List<string>();
        if (!allowExisting)
        {
            var existing = (await SqlState.ReadIdentityUserIdsAsync(connection, cancellationToken)).ToHashSet(StringComparer.Ordinal);
            differences.AddRange(source.Users
                .Where(user => existing.Contains(user.Id))
                .Select(user => $"AspNetUsers[{user.Id}]: an identity account already carries a source user id"));
        }

        return new CheckResult("identity accounts", differences.Count == 0, source.Users.Count, differences);
    }

    private static IReadOnlyList<string> Accounted(LegacyDataset source)
    {
        var lines = new List<string>();
        lines.AddRange(source.Users.Select(user =>
            $"users[{user.Id}] {user.Email} ({user.Role}): not imported by design (identity accounts are created by admin setup)"));
        lines.AddRange(source.IdempotencyKeys.Select(record =>
            $"idempotencyKeys[{record.Key}] -> {record.Value.OrderId}: not imported by design (runtime checkout idempotency state)"));
        return lines;
    }
}
