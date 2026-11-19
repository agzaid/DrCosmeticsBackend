using System.Text.Json;
using LumaBeauty.Infrastructure.Seed;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// The reconciliation must be a real proof: after a clean import it passes, and any single-row edit made
/// directly in SQL makes it fail and name the entity and field. SQL edits stay inside the database's own
/// constraint rules (a tamper the database would reject could never reach a real cutover target anyway).
/// </summary>
public sealed class LegacyDataReconcileTests : IClassFixture<LegacyDatabaseFixture>, IAsyncLifetime
{
    private readonly LegacyDatabaseFixture _database;
    private string _source = string.Empty;
    private LegacyDataset _dataset = new();

    public LegacyDataReconcileTests(LegacyDatabaseFixture database)
    {
        _database = database;
    }

    public async Task InitializeAsync()
    {
        await _database.ResetAsync();
        _dataset = await LegacyTestTool.LoadDatasetAsync();
        _source = await LegacyTestTool.WriteSourceAsync(_dataset);
        await _database.ImportAsync(_dataset, LegacyImportScope.Full);
    }

    public Task DisposeAsync()
    {
        File.Delete(_source);
        return Task.CompletedTask;
    }

    public static TheoryData<string, string, string[]> Tampering => new()
    {
        {
            "variant price",
            "UPDATE ProductVariants SET Price = Price + 1 WHERE Id = 'var-1-1'",
            ["variants[var-1-1].Price"]
        },
        {
            "variant stock",
            "UPDATE ProductVariants SET Stock = Stock + 1 WHERE Id = 'var-1-1'",
            ["variants[var-1-1].Stock"]
        },
        {
            "product Arabic name",
            "UPDATE Products SET NameAr = NameAr + N'x' WHERE Id = 'prod-1'",
            ["products[prod-1].NameAr"]
        },
        {
            "coupon usage",
            "UPDATE DiscountCodes SET CurrentUsage = CurrentUsage + 1 WHERE Code = 'WELCOME15'",
            ["coupons[WELCOME15].CurrentUsage"]
        },
        {
            "order total (subtotal and total moved together)",
            "UPDATE Orders SET Subtotal = Subtotal + 10, Total = Total + 10 WHERE Id = 'ord-1002'",
            ["orders[ord-1002].Subtotal", "orders[ord-1002].Total"]
        },
        {
            "order status history note",
            "UPDATE OrderStatusHistory SET Note = N'edited later' WHERE OrderId = 'ord-1001' AND Status = 'Shipped'",
            ["order status history[ord-1001#2].Note"]
        },
        {
            "order status history timestamp",
            "UPDATE OrderStatusHistory SET ChangedAtUtc = DATEADD(second, 1, ChangedAtUtc) WHERE OrderId = 'ord-1001' AND Status = 'Pending'",
            ["order status history[ord-1001#0].ChangedAtUtc"]
        },
        {
            "deleted order item",
            "DELETE FROM OrderItems WHERE OrderId = 'ord-1002'",
            ["order items[ord-1002_", "missing in SQL"]
        },
        {
            "changed banner text",
            "UPDATE PromotionalBanners SET TitleEn = N'Hacked banner' WHERE Id = 'banner-1'",
            ["banners[banner-1].TitleEn"]
        },
        {
            "brand resolved through the brand table",
            "UPDATE Brands SET Name = N'Renamed Brand' WHERE Name = N'Botanica Haircare'",
            ["products[prod-11].BrandName", "brands["]
        },
        {
            "image order",
            "UPDATE ProductImages SET SortOrder = 5 WHERE ProductId = 'prod-1' AND SortOrder = 0",
            ["product images[prod-1#"]
        },
        {
            "skin type list",
            "UPDATE Products SET SkinTypes = N'[\"oily\"]' WHERE Id = 'prod-2'",
            ["product skin types[prod-2#"]
        },
        {
            "payment inference",
            "UPDATE Orders SET PaymentCollectedBy = N'someone-else' WHERE Id = 'ord-1001'",
            ["orders[ord-1001].PaymentCollectedBy"]
        },
        {
            "extra product",
            """
            INSERT INTO Products (Id, NameEn, NameAr, BrandId, CategoryId, DescriptionEn, DescriptionAr, IngredientsEn,
                IngredientsAr, HowToUseEn, HowToUseAr, Price, Rating, ReviewsCount, SkinTypes, IsFeatured, IsNewArrival,
                IsBestSeller, Status, CreatedAtUtc, UpdatedAtUtc)
            SELECT 'prod-extra', N'x', N'x', BrandId, CategoryId, N'', N'', N'', N'', N'', N'', 1, 0, 0, N'[]', 0, 0, 0,
                'Published', SYSUTCDATETIME(), SYSUTCDATETIME()
            FROM Products WHERE Id = 'prod-1'
            """,
            ["products[prod-extra]: extra row in SQL"]
        },
        {
            "extra variant",
            """
            INSERT INTO ProductVariants (Id, ProductId, Sku, Price, Stock, IsActive, CreatedAtUtc, UpdatedAtUtc)
            VALUES ('var-extra', 'prod-1', 'EXTRA-SKU', 1, 1, 1, SYSUTCDATETIME(), SYSUTCDATETIME())
            """,
            ["variants[var-extra]: extra row in SQL"]
        },
        {
            "extra coupon",
            """
            INSERT INTO DiscountCodes (Code, Type, Value, MinOrderAmount, ExpiryDateUtc, UsageLimit, CurrentUsage, IsActive, CreatedAtUtc)
            VALUES ('EXTRA5', 'Fixed', 5, 0, SYSUTCDATETIME(), 0, 0, 1, SYSUTCDATETIME())
            """,
            ["coupons[EXTRA5]: extra row in SQL"]
        },
        {
            "extra banner",
            """
            INSERT INTO PromotionalBanners (Id, TitleEn, TitleAr, SubtitleEn, SubtitleAr, BadgeEn, BadgeAr, CtaTextEn,
                CtaTextAr, ImageUrl, Active, SortOrder)
            VALUES ('banner-extra', N'', N'', N'', N'', N'', N'', N'', N'', N'', 1, 99)
            """,
            ["banners[banner-extra]: extra row in SQL"]
        },
        {
            "extra category",
            """
            INSERT INTO Categories (Id, Slug, NameEn, NameAr, DescriptionEn, DescriptionAr, IconName, ImageUrl, SortOrder)
            VALUES ('cat-extra', 'category-extra', N'x', N'x', N'', N'', N'', N'', 99)
            """,
            ["categories[category-extra]: extra row in SQL"]
        },
        {
            "extra order",
            """
            INSERT INTO Orders (Id, OrderNumber, Origin, AddressFullName, AddressMobileNumber, AddressGovernorate,
                AddressCity, AddressStreetAddress, Subtotal, DiscountAmount, DeliveryFee, Total, Currency, PaymentMethod,
                PaymentStatus, Status, StockRestored, CreatedAtUtc, UpdatedAtUtc)
            VALUES ('ord-extra', 'LUM-999999', 'Customer', N'x', N'x', N'x', N'x', N'x', 10, 0, 0, 10, 'EGP',
                'cash_on_delivery', 'Unpaid', 'Pending', 0, SYSUTCDATETIME(), SYSUTCDATETIME())
            """,
            ["orders[ord-extra]: extra row in SQL"]
        }
    };

    [Fact]
    public async Task An_untouched_database_passes_and_accounts_for_the_users_it_does_not_import()
    {
        var run = await ReconcileAsync();

        Assert.True(run.ExitCode == 0, run.All);
        Assert.Contains("RESULT: PASS", run.Output);
        Assert.Contains(
            "accounted: users[user-customer] sarah@example.com (customer): not imported by design (identity accounts are created by admin setup)",
            run.Output);
        Assert.Contains("accounted: idempotencyKeys[idemp_1]", run.Output);
    }

    [Theory]
    [MemberData(nameof(Tampering))]
    public async Task A_single_row_edit_in_SQL_fails_the_reconciliation_and_names_the_difference(
        string description, string sql, string[] expectedFragments)
    {
        await _database.ExecuteAsync(sql);

        var run = await ReconcileAsync();

        Assert.True(run.ExitCode == 1, $"{description}: reconcile should fail.{Environment.NewLine}{run.All}");
        Assert.Contains("RESULT: FAIL", run.Output);
        foreach (var fragment in expectedFragments)
        {
            Assert.Contains(fragment, run.Output);
        }
    }

    [Fact]
    public async Task Ignore_stock_tolerates_a_stock_change_and_nothing_else()
    {
        await _database.ExecuteAsync("UPDATE ProductVariants SET Stock = Stock + 7 WHERE Id = 'var-1-1'");

        var stockOnly = await ReconcileAsync("--ignore-stock");
        Assert.True(stockOnly.ExitCode == 0, stockOnly.All);
        Assert.Contains("sum of variant stock (ignored)", stockOnly.Output);

        await _database.ExecuteAsync("UPDATE ProductVariants SET Price = Price + 1 WHERE Id = 'var-1-1'");
        var withPrice = await ReconcileAsync("--ignore-stock");
        Assert.Equal(1, withPrice.ExitCode);
        Assert.Contains("variants[var-1-1].Price", withPrice.Output);
        Assert.DoesNotContain("variants[var-1-1].Stock", withPrice.Output);
    }

    [Fact]
    public async Task An_identity_account_carrying_a_source_user_id_fails_unless_explicitly_allowed()
    {
        await _database.ExecuteAsync(
            """
            INSERT INTO AspNetUsers (Id, FullName, EmailConfirmed, PhoneNumberConfirmed, TwoFactorEnabled, LockoutEnabled, AccessFailedCount)
            VALUES ('user-customer', N'Sarah', 1, 0, 0, 0, 0)
            """);

        var strict = await ReconcileAsync();
        var allowed = await ReconcileAsync("--allow-existing-users");

        Assert.Equal(1, strict.ExitCode);
        Assert.Contains("AspNetUsers[user-customer]", strict.Output);
        Assert.True(allowed.ExitCode == 0, allowed.All);
    }

    [Fact]
    public async Task A_sequence_that_could_hand_out_an_imported_number_fails_the_reconciliation()
    {
        await _database.ExecuteAsync("ALTER SEQUENCE OrderNumberSeq RESTART WITH 100001");

        var run = await ReconcileAsync();

        Assert.Equal(1, run.ExitCode);
        Assert.Contains("OrderNumberSeq is at 100001", run.Output);
    }

    [Fact]
    public async Task The_json_report_lists_every_difference_and_never_the_connection_string()
    {
        await _database.ExecuteAsync("UPDATE ProductVariants SET Price = Price + 1, Stock = Stock + 1 WHERE Id = 'var-1-1'");
        var report = Path.Combine(Path.GetTempPath(), $"luma-legacy-report-{Guid.NewGuid():N}.json");
        try
        {
            var run = await ReconcileAsync("--report", report);

            Assert.Equal(1, run.ExitCode);
            var text = await File.ReadAllTextAsync(report);
            using var json = JsonDocument.Parse(text);
            Assert.False(json.RootElement.GetProperty("passed").GetBoolean());
            var variants = json.RootElement.GetProperty("checks").EnumerateArray()
                .Single(check => check.GetProperty("name").GetString() == "variants");
            var differences = variants.GetProperty("differences").EnumerateArray().Select(d => d.GetString()).ToList();
            Assert.Contains(differences, difference => difference!.StartsWith("variants[var-1-1].Price", StringComparison.Ordinal));
            Assert.Contains(differences, difference => difference!.StartsWith("variants[var-1-1].Stock", StringComparison.Ordinal));
            Assert.DoesNotContain("Trusted_Connection", text, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            File.Delete(report);
        }
    }

    private Task<ToolRun> ReconcileAsync(params string[] extra) =>
        LegacyTestTool.RunAsync(
            ["reconcile", "--source", _source, "--connection", _database.ConnectionString, .. extra]);
}
