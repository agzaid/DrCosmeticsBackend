using System.Net;
using System.Text.Json.Nodes;

namespace LumaBeauty.IntegrationTests;

/// <summary>Shared helpers for the administration/fulfilment test classes (own admin, own products, own orders).</summary>
public abstract class AdminTestBase : ApiTestBase
{
    protected AdminTestBase(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    protected sealed record PlacedOrder(ApiSession Buyer, string OrderId, string OrderNumber, decimal Total);

    protected async Task<ApiSession> NewAdminAsync()
    {
        var (session, _) = await NewLoggedInSessionAsync(admin: true);
        await session.RefreshCsrfAsync();
        return session;
    }

    /// <summary>A fresh purchasable variant of its own product (isolated from the shared seeded stock).</summary>
    protected async Task<string> NewVariantAsync(decimal price = 380m, int stock = 50)
    {
        var admin = await NewAdminAsync();
        var product = await CreateProductAsync(
            admin, UniqueName("Fixture Product"), price, VariantPayload(null, UniqueSku(), price, stock));
        return product["variants"]![0]!["id"]!.GetValue<string>();
    }

    protected static string UniqueSku() => "TST-" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();

    protected static string UniqueName(string prefix) => $"{prefix} {Guid.NewGuid().ToString("N")[..10]}";

    protected static object VariantPayload(
        string? id, string sku, decimal price, int stock, bool isActive = true, string? size = "8g") => new
        {
            id,
            sku,
            shadeName = (object?)null,
            shadeHex = (string?)null,
            size,
            price,
            stock,
            isActive
        };

    /// <summary>
    /// A create/update payload. A product is saved against the brand's and the category's keys, so that is what the
    /// payload carries; the unresolved spellings (a brand's name, a category's slug) belong to
    /// <see cref="ProductPayloadAsync"/>, and passing one here is exactly how a test proves they are refused.
    /// </summary>
    protected static object ProductPayload(
        string nameEn,
        string nameAr,
        decimal price,
        object[] variants,
        string brandId,
        string categoryId,
        string status = "published") => new
        {
            name = new { en = nameEn, ar = nameAr },
            brandId,
            categoryId,
            subCategory = "Test",
            description = new { en = "Description EN", ar = "وصف المنتج" },
            ingredients = new { en = "Ingredients EN", ar = "المكونات" },
            howToUse = new { en = "Use daily", ar = "استخدمي يوميا" },
            price,
            originalPrice = (decimal?)null,
            rating = 0m,
            reviewsCount = 0,
            images = new[] { "https://example.com/test.jpg" },
            skinType = new[] { "all" },
            finish = (string?)null,
            coverage = (string?)null,
            shadeFamily = (string?)null,
            isFeatured = false,
            isNewArrival = false,
            isBestSeller = false,
            status,
            variants
        };

    /// <summary>The same payload named the way a person thinks of the catalogue: a brand's display name and a
    /// category's slug, resolved here to the keys the API saves against.</summary>
    protected async Task<object> ProductPayloadAsync(
        string nameEn,
        string nameAr,
        decimal price,
        object[] variants,
        string brand = "Luma Signature",
        string category = "makeup",
        string status = "published") =>
        ProductPayload(
            nameEn, nameAr, price, variants,
            await BrandKeyAsync(brand), await CategoryKeyAsync(category), status);

    /// <summary>Creates a published product with the given variants and returns the admin product JSON.</summary>
    protected async Task<JsonNode> CreateProductAsync(
        ApiSession admin, string nameEn, decimal price, params object[] variants)
    {
        var response = await admin.SendAsync(
            HttpMethod.Post,
            "/api/v1/admin/products",
            await ProductPayloadAsync(nameEn, "منتج " + nameEn, price, variants));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await ApiSession.ReadJsonAsync(response))["product"]!;
    }

    protected async Task<PlacedOrder> PlaceOrderAsync(
        (string VariantId, int Quantity)[] items, string? coupon = null)
    {
        var (buyer, _) = await NewLoggedInSessionAsync();
        var quote = await buyer.QuoteAsync(items, coupon);
        var token = quote["quoteToken"]!.GetValue<string>();

        var response = await buyer.PlaceOrderAsync(token, NewIdempotencyKey(), items, coupon);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var order = (await ApiSession.ReadJsonAsync(response))["order"]!;
        return new PlacedOrder(
            buyer,
            order["id"]!.GetValue<string>(),
            order["orderNumber"]!.GetValue<string>(),
            (decimal)order["total"]!);
    }

    /// <summary>The owner's view of the order, read back through the API.</summary>
    protected async Task<JsonNode> ReadOrderAsync(ApiSession buyer, string orderId)
    {
        var response = await buyer.Client.GetAsync($"/api/v1/orders/{orderId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ApiSession.ReadJsonAsync(response))["order"]!;
    }

    protected Task<HttpResponseMessage> PatchStatusAsync(
        ApiSession admin, string orderId, string status, string? note = null) =>
        admin.SendAsync(
            HttpMethod.Patch, $"/api/v1/admin/orders/{orderId}/status", new { status, note });

    protected Task<HttpResponseMessage> CollectAsync(ApiSession admin, string orderId, decimal? amount) =>
        admin.SendAsync(
            HttpMethod.Post, $"/api/v1/admin/orders/{orderId}/payment/collect", new { amount });

    protected static string ErrorCodeOf(JsonNode problem) => problem["errorCode"]!.GetValue<string>();

    protected static string[] StatusHistoryOf(JsonNode order) =>
        order["statusHistory"]!.AsArray().Select(entry => entry!["status"]!.GetValue<string>()).ToArray();

    protected async Task<JsonNode> MetricsAsync(ApiSession admin)
    {
        var response = await admin.Client.GetAsync("/api/v1/admin/metrics");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ApiSession.ReadJsonAsync(response))["metrics"]!;
    }
}
