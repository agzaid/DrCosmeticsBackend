using System.Net;
using System.Text.Json.Nodes;

namespace LumaBeauty.IntegrationTests;

/// <summary>A-35: stock administration through the API, with optimistic versions and a complete audit trail.</summary>
public sealed class InventoryAdministrationTests : ApiTestBase
{
    public InventoryAdministrationTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private static async Task<JsonNode> ReadVariantAsync(
        ApiSession session, string path, string variantId)
    {
        var response = await session.Client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ApiSession.ReadJsonAsync(response);
        return body["product"]!["variants"]!.AsArray()
            .Single(item => item!["id"]!.GetValue<string>() == variantId)!;
    }

    [Fact]
    public async Task Only_admin_reads_expose_the_variant_version()
    {
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);
        var visitor = NewSession();

        var adminVariant = await ReadVariantAsync(admin, "/api/v1/admin/products/prod-1", "var-1-1");
        var publicVariant = await ReadVariantAsync(visitor, "/api/v1/products/prod-1", "var-1-1");

        Assert.False(string.IsNullOrEmpty(adminVariant["version"]?.GetValue<string>()));
        Assert.Null(publicVariant["version"]);

        var adminList = await admin.Client.GetAsync("/api/v1/admin/products?pageSize=60");
        var listed = (await ApiSession.ReadJsonAsync(adminList))["products"]![0]!["variants"]![0]!;
        Assert.False(string.IsNullOrEmpty(listed["version"]?.GetValue<string>()));
    }

    [Fact]
    public async Task Absolute_set_with_the_current_version_applies_and_with_a_stale_version_conflicts()
    {
        const string variant = "var-4-1";
        await SetStockAsync(variant, 20);
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);
        var productId = await ProductIdOfAsync(variant);
        var mark = await LedgerHighWaterAsync(variant);

        var version = (await ReadVariantAsync(admin, $"/api/v1/admin/products/{productId}", variant))["version"]!
            .GetValue<string>();

        var applied = await AdminAdjustStockAsync(admin, variant, newStock: 33, expectedVersion: version);
        Assert.Equal(HttpStatusCode.OK, applied.StatusCode);
        Assert.Equal(33, await StockOfAsync(variant));

        // The same (now stale) version must not overwrite anything.
        var stale = await AdminAdjustStockAsync(admin, variant, newStock: 5, expectedVersion: version);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("InventoryConflict", (await ApiSession.ReadJsonAsync(stale))["errorCode"]!.GetValue<string>());
        Assert.Equal(33, await StockOfAsync(variant));

        var ledger = await LedgerSinceAsync(variant, mark);
        Assert.Single(ledger);
        AssertLedgerChain(ledger, 20, 33);
        Assert.Equal(13, ledger[0].Delta);
    }

    [Fact]
    public async Task A_purchase_after_the_admin_loaded_the_variant_invalidates_the_version_instead_of_being_overwritten()
    {
        const string variant = "var-5-1";
        await SetStockAsync(variant, 20);
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);
        var productId = await ProductIdOfAsync(variant);
        var version = (await ReadVariantAsync(admin, $"/api/v1/admin/products/{productId}", variant))["version"]!
            .GetValue<string>();

        var items = new[] { (variant, 4) };
        var (buyer, token) = await QuotedBuyerAsync(items);
        var purchase = await buyer.PlaceOrderAsync(token, NewIdempotencyKey(), items);
        Assert.Equal(HttpStatusCode.Created, purchase.StatusCode);
        Assert.Equal(16, await StockOfAsync(variant));

        var mark = await LedgerHighWaterAsync(variant);
        var rejected = await AdminAdjustStockAsync(admin, variant, newStock: 50, expectedVersion: version);

        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        Assert.Equal(16, await StockOfAsync(variant));
        Assert.Empty(await LedgerSinceAsync(variant, mark));
    }

    [Theory]
    [InlineData(0, null, "delta")]
    [InlineData(null, -1, "newStock")]
    public async Task Invalid_adjustments_are_rejected_before_any_change(int? delta, int? newStock, string field)
    {
        const string variant = "var-6-1";
        await SetStockAsync(variant, 20);
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);
        var mark = await LedgerHighWaterAsync(variant);

        var response = await AdminAdjustStockAsync(admin, variant, delta, newStock, expectedVersion: "AAAAAAAAB9E=");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await ApiSession.ReadJsonAsync(response);
        Assert.NotNull(body["errors"]![field]);
        Assert.Equal(20, await StockOfAsync(variant));
        Assert.Empty(await LedgerSinceAsync(variant, mark));
    }

    [Fact]
    public async Task A_delta_that_would_make_stock_negative_is_refused_and_not_audited()
    {
        const string variant = "var-7-1";
        await SetStockAsync(variant, 3);
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);
        var mark = await LedgerHighWaterAsync(variant);

        var response = await AdminAdjustStockAsync(admin, variant, delta: -4);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(3, await StockOfAsync(variant));
        Assert.Empty(await LedgerSinceAsync(variant, mark));
    }
}
