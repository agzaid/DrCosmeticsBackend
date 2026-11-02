using Microsoft.Data.SqlClient;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// Unsafe direct writes (an operator's UPDATE, a buggy script, a future code path that skips the handlers)
/// must be rejected by SQL Server itself. Every statement is run inside a transaction that is always rolled
/// back, so a constraint that is missing shows up as a failed assertion and never corrupts later tests.
/// </summary>
public sealed class DatabaseConstraintTests : ApiTestBase
{
    private const int CheckOrForeignKeyViolation = 547;

    public DatabaseConstraintTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    /// <summary>
    /// description, statement, SQL error numbers that count as a rejection, and the constraint or index that must be
    /// named in the error. Where two constraints legitimately overlap (a negative total also breaks the arithmetic)
    /// either name is accepted, but a row can never pass because some unrelated constraint fired.
    /// </summary>
    public static TheoryData<string, string, string, string> RejectedWrites => new()
    {
        { "negative stock", "UPDATE ProductVariants SET Stock = -1 WHERE Id = 'var-1-1'", "547", "CK_ProductVariants_Stock" },
        { "negative variant price", "UPDATE ProductVariants SET Price = -1 WHERE Id = 'var-1-1'", "547", "CK_ProductVariants_Price" },
        { "order status outside the state machine", "UPDATE Orders SET Status = 'Teleported' WHERE Id = 'ord-1002'", "547", "CK_Orders_Status" },
        { "payment status outside the model", "UPDATE Orders SET PaymentStatus = 'Refunded' WHERE Id = 'ord-1002'", "547", "CK_Orders_PaymentStatus|CK_Orders_PaymentCollection" },
        { "origin outside the model", "UPDATE Orders SET Origin = 'Telepathy' WHERE Id = 'ord-1002'", "547", "CK_Orders_Origin" },
        {
            "collected without who/when/how much",
            "UPDATE Orders SET PaymentStatus = 'Collected' WHERE Id = 'ord-1002'",
            "547",
            "CK_Orders_PaymentCollection"
        },
        {
            "collected amount that differs from the order total",
            "UPDATE Orders SET PaymentStatus = 'Collected', PaymentCollectedAmount = Total - 1, " +
            "PaymentCollectedAtUtc = SYSUTCDATETIME(), PaymentCollectedBy = 'script' WHERE Id = 'ord-1002'",
            "547",
            "CK_Orders_PaymentCollection"
        },
        {
            "unpaid order carrying collection details",
            "UPDATE Orders SET PaymentCollectedAmount = Total WHERE Id = 'ord-1002'",
            "547",
            "CK_Orders_PaymentCollection"
        },
        {
            "cancelling an order whose payment was collected",
            "UPDATE Orders SET Status = 'Cancelled' WHERE Id = 'ord-1001'",
            "547",
            "CK_Orders_CancelledIsUncollected"
        },
        {
            "stock marked restored on an order that is not cancelled",
            "UPDATE Orders SET StockRestored = 1 WHERE Id = 'ord-1002'",
            "547",
            "CK_Orders_StockRestoredOnlyWhenCancelled"
        },
        { "total that does not add up", "UPDATE Orders SET Total = Total + 1 WHERE Id = 'ord-1002'", "547", "CK_Orders_TotalArithmetic" },
        {
            "discount larger than the subtotal",
            "UPDATE Orders SET DiscountAmount = Subtotal + 1, Total = Subtotal - (Subtotal + 1) + DeliveryFee WHERE Id = 'ord-1002'",
            "547",
            "CK_Orders_DiscountWithinSubtotal"
        },
        { "negative order total", "UPDATE Orders SET Total = -5 WHERE Id = 'ord-1002'", "547", "CK_Orders_Total|CK_Orders_TotalArithmetic" },
        { "order line with zero quantity", "UPDATE OrderItems SET Quantity = 0 WHERE OrderId = 'ord-1002'", "547", "CK_OrderItems_Quantity" },
        { "order line with negative price", "UPDATE OrderItems SET UnitPrice = -1 WHERE OrderId = 'ord-1002'", "547", "CK_OrderItems_UnitPrice" },
        {
            "deleting a product that orders refer to",
            "DELETE FROM Products WHERE Id = 'prod-10'",
            "547",
            "FK_OrderItems_Products_ProductId|FK_OrderItems_ProductVariants_VariantId"
        },
        {
            "deleting a variant that orders refer to",
            "DELETE FROM ProductVariants WHERE Id = 'var-10-1'",
            "547",
            "FK_OrderItems_ProductVariants_VariantId"
        },
        {
            "coupon used beyond its limit",
            "UPDATE DiscountCodes SET CurrentUsage = UsageLimit + 1 WHERE Code = 'WELCOME15'",
            "547",
            "CK_DiscountCodes_UsageWithinLimit"
        },
        { "negative coupon usage", "UPDATE DiscountCodes SET CurrentUsage = -1 WHERE Code = 'WELCOME15'", "547", "CK_DiscountCodes_CurrentUsage" },
        {
            "duplicate SKU",
            "UPDATE ProductVariants SET Sku = (SELECT Sku FROM ProductVariants WHERE Id = 'var-1-2') WHERE Id = 'var-1-1'",
            "2601,2627",
            "IX_ProductVariants_Sku"
        },
        {
            "duplicate order number",
            "UPDATE Orders SET OrderNumber = (SELECT OrderNumber FROM Orders WHERE Id = 'ord-1001') WHERE Id = 'ord-1002'",
            "2601,2627",
            "IX_Orders_OrderNumber"
        }
    };

    [Theory]
    [MemberData(nameof(RejectedWrites))]
    public async Task Database_rejects_unsafe_direct_write(
        string description, string sql, string acceptedErrors, string expectedNames)
    {
        var accepted = acceptedErrors.Split(',').Select(int.Parse).ToArray();
        var names = expectedNames.Split('|');

        await using var connection = new SqlConnection(Fixture.ApplicationConnectionString);
        await connection.OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();

        try
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;

            var exception = await Assert.ThrowsAsync<SqlException>(() => command.ExecuteNonQueryAsync());
            Assert.True(
                accepted.Contains(exception.Number),
                $"'{description}' failed with SQL error {exception.Number} ({exception.Message}); expected one of {acceptedErrors}.");
            Assert.True(
                names.Any(name => exception.Message.Contains(name, StringComparison.Ordinal)),
                $"'{description}' was rejected by something other than {expectedNames}: {exception.Message}");
        }
        finally
        {
            await transaction.RollbackAsync();
        }
    }

    [Fact]
    public async Task Idempotency_keys_are_compared_exactly_not_case_or_accent_insensitively()
    {
        await using var connection = new SqlConnection(Fixture.ApplicationConnectionString);
        await connection.OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();

        try
        {
            async Task InsertAsync(string key)
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText =
                    """
                    INSERT INTO CheckoutIdempotency (Id, Scope, [Key], Fingerprint, Status, CreatedAtUtc)
                    VALUES (@id, 'customer:binary-collation-test', @key, 'fp', 'Reserved', SYSUTCDATETIME())
                    """;
                command.Parameters.AddWithValue("@id", $"idem-{Guid.NewGuid():N}");
                command.Parameters.AddWithValue("@key", key);
                await command.ExecuteNonQueryAsync();
            }

            await InsertAsync("AbCdEf1234567890");
            await InsertAsync("abcdef1234567890");
            await InsertAsync("ABCDEF1234567890");

            var duplicate = await Assert.ThrowsAsync<SqlException>(() => InsertAsync("AbCdEf1234567890"));
            Assert.Contains(duplicate.Number, new[] { 2601, 2627 });
        }
        finally
        {
            await transaction.RollbackAsync();
        }
    }

    [Fact]
    public async Task Machine_keys_use_binary_collation_while_text_uses_the_arabic_database_collation()
    {
        Assert.Equal(
            "Arabic_100_CI_AI",
            await ScalarAsync<string>("SELECT CAST(DATABASEPROPERTYEX(DB_NAME(), 'Collation') AS nvarchar(128))"));

        var binary = await ScalarAsync<int>(
            """
            SELECT COUNT(*)
            FROM sys.columns c
            JOIN sys.tables t ON t.object_id = c.object_id
            WHERE c.collation_name = 'Latin1_General_100_BIN2'
              AND (   (t.name = 'CheckoutIdempotency' AND c.name IN ('Scope', 'Key'))
                   OR (t.name = 'GuestSessions' AND c.name IN ('SecretHash'))
                   OR (t.name = 'ProductVariants' AND c.name = 'Sku')
                   OR (t.name = 'Orders' AND c.name = 'OrderNumber')
                   OR (t.name = 'DiscountCodes' AND c.name = 'Code'))
            """);
        Assert.Equal(6, binary);

        var arabicText = await ScalarAsync<int>(
            """
            SELECT COUNT(*)
            FROM sys.columns c
            JOIN sys.tables t ON t.object_id = c.object_id
            WHERE t.name = 'Products' AND c.name IN ('NameEn', 'NameAr', 'DescriptionEn', 'DescriptionAr')
              AND c.collation_name = 'Arabic_100_CI_AI'
            """);
        Assert.Equal(4, arabicText);
    }
}
