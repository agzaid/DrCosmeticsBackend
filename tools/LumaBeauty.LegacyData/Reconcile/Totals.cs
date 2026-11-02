using System.Globalization;
using LumaBeauty.Infrastructure.Seed;
using Microsoft.Data.SqlClient;

namespace LumaBeauty.LegacyData.Reconcile;

internal sealed record TotalLine(string Label, string Source, string Sql, bool Match);

/// <summary>
/// Control totals computed twice and compared: from the raw source document and by aggregate queries in SQL.
/// A line is a plain label/value pair so both sides can be printed side by side.
/// </summary>
internal static class Totals
{
    private const string Absent = "-";
    public const string StockLabel = "sum of variant stock";

    private static readonly string[] OrderStatuses = ["Pending", "Confirmed", "Shipped", "Delivered", "Cancelled"];

    public static IReadOnlyList<KeyValuePair<string, string>> FromSource(
        LegacyDataset source, ExpectedState expected, bool includeOrders)
    {
        var lines = new List<KeyValuePair<string, string>>
        {
            Count("categories", source.Categories.Count),
            Count("brands (incl. created missing brands)", expected.Brands.Count),
            Count("banners", source.Banners.Count),
            Count("coupons", source.DiscountCodes.Count),
            Count("products", source.Products.Count),
            Count("variants", source.Products.Sum(product => product.Variants.Count)),
            Count("product images", source.Products.Sum(product => product.Images.Count)),
            Count("product skin types", source.Products.Sum(product => product.SkinType?.Count ?? 0)),
            Line(StockLabel, source.Products.Sum(product => product.Variants.Sum(variant => (long)variant.Stock))),
            Money("sum of variant prices", source.Products.Sum(product => product.Variants.Sum(variant => variant.Price)))
        };

        if (includeOrders)
        {
            lines.Add(Count("orders", source.Orders.Count));
            lines.Add(Count("order items", source.Orders.Sum(order => order.Items.Count)));
            lines.Add(Count("order status history rows", source.Orders.Sum(order => order.StatusHistory.Count)));
            lines.Add(Money("sum of order totals", source.Orders.Sum(order => order.Total)));
            lines.Add(Money("non-cancelled order total", source.Orders
                .Where(order => !IsStatus(order, "Cancelled")).Sum(order => order.Total)));
            lines.Add(Money("collected total (Delivered orders)", source.Orders
                .Where(order => IsStatus(order, "Delivered")).Sum(order => order.Total)));
            foreach (var status in OrderStatuses)
            {
                lines.Add(Count($"orders {status}", source.Orders.Count(order => IsStatus(order, status))));
            }
        }

        foreach (var coupon in source.DiscountCodes)
        {
            lines.Add(Count($"coupon usage {coupon.Code.Trim().ToUpperInvariant()}", coupon.CurrentUsage));
        }

        return lines;
    }

    public static async Task<IReadOnlyList<KeyValuePair<string, string>>> FromSqlAsync(
        SqlConnection connection, bool includeOrders, CancellationToken cancellationToken)
    {
        var lines = new List<KeyValuePair<string, string>>
        {
            Count("categories", await ScalarAsync<int>(connection, "SELECT COUNT(*) FROM Categories", cancellationToken)),
            Count("brands (incl. created missing brands)", await ScalarAsync<int>(connection, "SELECT COUNT(*) FROM Brands", cancellationToken)),
            Count("banners", await ScalarAsync<int>(connection, "SELECT COUNT(*) FROM PromotionalBanners", cancellationToken)),
            Count("coupons", await ScalarAsync<int>(connection, "SELECT COUNT(*) FROM DiscountCodes", cancellationToken)),
            Count("products", await ScalarAsync<int>(connection, "SELECT COUNT(*) FROM Products", cancellationToken)),
            Count("variants", await ScalarAsync<int>(connection, "SELECT COUNT(*) FROM ProductVariants", cancellationToken)),
            Count("product images", await ScalarAsync<int>(connection, "SELECT COUNT(*) FROM ProductImages", cancellationToken)),
            Count("product skin types", await ScalarAsync<int>(
                connection,
                "SELECT COUNT(*) FROM Products p CROSS APPLY OPENJSON(p.SkinTypes)",
                cancellationToken)),
            Line(StockLabel, await ScalarAsync<long>(
                connection, "SELECT COALESCE(SUM(CAST(Stock AS bigint)), 0) FROM ProductVariants", cancellationToken)),
            Money("sum of variant prices", await ScalarAsync<decimal>(
                connection, "SELECT COALESCE(SUM(Price), 0) FROM ProductVariants", cancellationToken))
        };

        if (includeOrders)
        {
            lines.Add(Count("orders", await ScalarAsync<int>(connection, "SELECT COUNT(*) FROM Orders", cancellationToken)));
            lines.Add(Count("order items", await ScalarAsync<int>(connection, "SELECT COUNT(*) FROM OrderItems", cancellationToken)));
            lines.Add(Count("order status history rows", await ScalarAsync<int>(
                connection, "SELECT COUNT(*) FROM OrderStatusHistory", cancellationToken)));
            lines.Add(Money("sum of order totals", await ScalarAsync<decimal>(
                connection, "SELECT COALESCE(SUM(Total), 0) FROM Orders", cancellationToken)));
            lines.Add(Money("non-cancelled order total", await ScalarAsync<decimal>(
                connection, "SELECT COALESCE(SUM(Total), 0) FROM Orders WHERE Status <> 'Cancelled'", cancellationToken)));
            lines.Add(Money("collected total (Delivered orders)", await ScalarAsync<decimal>(
                connection,
                "SELECT COALESCE(SUM(PaymentCollectedAmount), 0) FROM Orders WHERE PaymentStatus = 'Collected'",
                cancellationToken)));
            foreach (var status in OrderStatuses)
            {
                lines.Add(Count($"orders {status}", await ScalarAsync<int>(
                    connection, $"SELECT COUNT(*) FROM Orders WHERE Status = '{status}'", cancellationToken)));
            }
        }

        await using var command = new SqlCommand("SELECT Code, CurrentUsage FROM DiscountCodes ORDER BY Code", connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            lines.Add(Count($"coupon usage {reader.GetString(0)}", reader.GetInt32(1)));
        }

        return lines;
    }

    /// <summary>Pairs the two sides by label; a label present on one side only is a mismatch.</summary>
    public static IReadOnlyList<TotalLine> Join(
        IReadOnlyList<KeyValuePair<string, string>> source,
        IReadOnlyList<KeyValuePair<string, string>> sql,
        bool ignoreStock)
    {
        var sqlByLabel = sql.ToDictionary(line => line.Key, line => line.Value, StringComparer.Ordinal);
        var sourceLabels = source.Select(line => line.Key).ToHashSet(StringComparer.Ordinal);

        var joined = new List<TotalLine>();
        foreach (var (label, sourceValue) in source)
        {
            var sqlValue = sqlByLabel.GetValueOrDefault(label, Absent);
            var ignored = ignoreStock && label == StockLabel;
            joined.Add(new TotalLine(
                ignored ? label + " (ignored)" : label,
                sourceValue,
                sqlValue,
                ignored || string.Equals(sourceValue, sqlValue, StringComparison.Ordinal)));
        }

        foreach (var (label, sqlValue) in sql.Where(line => !sourceLabels.Contains(line.Key)))
        {
            joined.Add(new TotalLine(label, Absent, sqlValue, false));
        }

        return joined;
    }

    private static bool IsStatus(LegacyOrder order, string status) =>
        string.Equals(order.Status, status, StringComparison.OrdinalIgnoreCase);

    private static KeyValuePair<string, string> Count(string label, int value) =>
        new(label, value.ToString(CultureInfo.InvariantCulture));

    private static KeyValuePair<string, string> Line(string label, long value) =>
        new(label, value.ToString(CultureInfo.InvariantCulture));

    private static KeyValuePair<string, string> Money(string label, decimal value) =>
        new(label, value.ToString("F2", CultureInfo.InvariantCulture));

    private static async Task<T> ScalarAsync<T>(SqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync(cancellationToken))!;
    }
}
