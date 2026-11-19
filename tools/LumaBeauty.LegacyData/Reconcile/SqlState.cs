using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace LumaBeauty.LegacyData.Reconcile;

/// <summary>
/// What SQL Server actually holds, read with plain SQL through <see cref="SqlConnection"/>: no EF, no DbContext,
/// no mapping shared with the importer. Column names are the physical column names, except that brands and
/// categories are read by <c>Slug</c> and a product's brand and category are joined out to the brand's name
/// and the category's slug: the stored ids are minted keys the source document never sees.
/// </summary>
internal sealed class SqlState
{
    private SqlState()
    {
    }

    public RowSet Categories { get; private init; } = new("categories");
    public RowSet Brands { get; private init; } = new("brands");
    public RowSet Banners { get; private init; } = new("banners");
    public RowSet Coupons { get; private init; } = new("coupons");
    public RowSet Products { get; private init; } = new("products");
    public RowSet ProductImages { get; private init; } = new("product images");
    public RowSet SkinTypes { get; private init; } = new("product skin types");
    public RowSet Variants { get; private init; } = new("variants");
    public RowSet Orders { get; private init; } = new("orders");
    public RowSet OrderItems { get; private init; } = new("order items");
    public RowSet OrderHistory { get; private init; } = new("order status history");

    public static async Task<SqlState> ReadAsync(SqlConnection connection, bool includeOrders, CancellationToken cancellationToken)
    {
        return new SqlState
        {
            Categories = await QueryAsync(connection, "categories",
                "SELECT Slug, NameEn, NameAr, DescriptionEn, DescriptionAr, IconName, ImageUrl, SortOrder FROM Categories ORDER BY Slug",
                row => Text(row, "Slug"), cancellationToken),
            Brands = await QueryAsync(connection, "brands",
                "SELECT Slug, Name, Origin, LogoUrl FROM Brands ORDER BY Slug",
                row => Text(row, "Slug"), cancellationToken),
            Banners = await QueryAsync(connection, "banners",
                """
                SELECT Id, TitleEn, TitleAr, SubtitleEn, SubtitleAr, BadgeEn, BadgeAr, CtaTextEn, CtaTextAr,
                       CtaCategory, ImageUrl, DiscountCode, Active, SortOrder
                FROM PromotionalBanners ORDER BY Id
                """,
                row => Text(row, "Id"), cancellationToken),
            Coupons = await QueryAsync(connection, "coupons",
                """
                SELECT Code, Type, Value, MinOrderAmount, MaxDiscount, ExpiryDateUtc, UsageLimit, CurrentUsage, IsActive
                FROM DiscountCodes ORDER BY Code
                """,
                row => Text(row, "Code"), cancellationToken),
            Products = await QueryAsync(connection, "products",
                """
                SELECT p.Id, p.NameEn, p.NameAr, p.DescriptionEn, p.DescriptionAr, p.IngredientsEn, p.IngredientsAr,
                       p.HowToUseEn, p.HowToUseAr, b.Name AS BrandName, c.Slug AS CategorySlug, p.SubCategory, p.Price,
                       p.OriginalPrice, p.Rating, p.ReviewsCount, p.Finish, p.Coverage, p.ShadeFamily, p.IsFeatured,
                       p.IsNewArrival, p.IsBestSeller, p.Status, p.CreatedAtUtc
                FROM Products p
                    LEFT JOIN Brands b ON b.Id = p.BrandId
                    LEFT JOIN Categories c ON c.Id = p.CategoryId
                ORDER BY p.Id
                """,
                row => Text(row, "Id"), cancellationToken),
            ProductImages = await QueryAsync(connection, "product images",
                "SELECT ProductId, Url, SortOrder FROM ProductImages ORDER BY ProductId, SortOrder, Id",
                PositionWithin("ProductId"), cancellationToken),
            SkinTypes = await ReadSkinTypesAsync(connection, cancellationToken),
            Variants = await QueryAsync(connection, "variants",
                """
                SELECT Id, ProductId, Sku, ShadeNameEn, ShadeNameAr, ShadeHex, Size, Price, Stock, IsActive, CreatedAtUtc
                FROM ProductVariants ORDER BY Id
                """,
                row => Text(row, "Id"), cancellationToken),
            Orders = includeOrders ? await QueryAsync(connection, "orders",
                """
                SELECT Id, OrderNumber, CustomerId, CustomerEmail, GuestSessionId, Origin, AddressFullName,
                       AddressMobileNumber, AddressGovernorate, AddressCity, AddressStreetAddress, AddressBuildingApt,
                       AddressDeliveryNotes, Subtotal, DiscountAmount, DiscountCode, DeliveryFee, Total, Currency,
                       PaymentMethod, PaymentStatus, PaymentCollectedAtUtc, PaymentCollectedBy, PaymentCollectedAmount,
                       Status, StockRestored, CreatedAtUtc, UpdatedAtUtc
                FROM Orders ORDER BY Id
                """,
                row => Text(row, "Id"), cancellationToken) : new RowSet("orders"),
            OrderItems = includeOrders ? await QueryAsync(connection, "order items",
                """
                SELECT Id, OrderId, LineKey, ProductId, ProductNameEn, ProductNameAr, Brand, VariantId, VariantSku,
                       ShadeNameEn, ShadeNameAr, ShadeHex, Size, UnitPrice, Quantity, Image, StockAtPurchase
                FROM OrderItems ORDER BY Id
                """,
                row => Text(row, "Id"), cancellationToken) : new RowSet("order items"),
            OrderHistory = includeOrders ? await QueryAsync(connection, "order status history",
                "SELECT OrderId, Status, ChangedAtUtc, Note FROM OrderStatusHistory ORDER BY OrderId, Id",
                PositionWithin("OrderId"), cancellationToken) : new RowSet("order status history")
        };
    }

    public static async Task<IReadOnlyList<string>> ReadIdentityUserIdsAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        var ids = new List<string>();
        await using var command = new SqlCommand("SELECT Id FROM AspNetUsers", connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }

    /// <summary>
    /// The sequence's <c>current_value</c>: the last number handed out, or the number it will hand out next if
    /// none has been since it was created or restarted. Either way, a value above the highest imported number
    /// means no generated number can collide with an imported one.
    /// </summary>
    public static async Task<long> ReadOrderNumberSequenceAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            "SELECT CAST(current_value AS bigint) FROM sys.sequences WHERE name = N'OrderNumberSeq'", connection);
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is long number ? number : throw new InvalidOperationException("The OrderNumberSeq sequence does not exist.");
    }

    private static async Task<RowSet> ReadSkinTypesAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        var skinTypes = new RowSet("product skin types");
        await using var command = new SqlCommand("SELECT Id, SkinTypes FROM Products ORDER BY Id", connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var productId = reader.GetString(0);
            var json = reader.GetString(1);
            string[]? values;
            try
            {
                values = JsonSerializer.Deserialize<string[]>(json);
            }
            catch (JsonException)
            {
                values = null;
            }

            if (values is null)
            {
                skinTypes.Add($"{productId}#unreadable", new Row().Set("Value", json));
                continue;
            }

            for (var index = 0; index < values.Length; index++)
            {
                skinTypes.Add($"{productId}#{index}", new Row().Set("Value", values[index]));
            }
        }

        return skinTypes;
    }

    private static async Task<RowSet> QueryAsync(
        SqlConnection connection,
        string name,
        string sql,
        Func<Row, string> keyOf,
        CancellationToken cancellationToken)
    {
        var rows = new RowSet(name);
        await using var command = new SqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var row = new Row();
            for (var column = 0; column < reader.FieldCount; column++)
            {
                row.Set(reader.GetName(column), reader.IsDBNull(column) ? null : reader.GetValue(column));
            }

            rows.Add(keyOf(row), row);
        }

        return rows;
    }

    private static string Text(Row row, string column)
    {
        row.TryGet(column, out var value);
        return (string)value!;
    }

    /// <summary>Keys child rows as <c>{parent}#{position}</c> in the order the query returned them.</summary>
    private static Func<Row, string> PositionWithin(string parentColumn)
    {
        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        return row =>
        {
            var parent = Text(row, parentColumn);
            var position = positions.GetValueOrDefault(parent);
            positions[parent] = position + 1;
            return $"{parent}#{position}";
        };
    }
}
