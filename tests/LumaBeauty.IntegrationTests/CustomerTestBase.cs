using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;

namespace LumaBeauty.IntegrationTests;

/// <summary>Shared builders for the checkout / account / ownership suites: own products, coupons, raw requests.</summary>
public abstract class CustomerTestBase : ApiTestBase
{
    protected CustomerTestBase(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    protected sealed record TestProduct(
        string ProductId, string VariantId, string Sku, string NameEn, string NameAr, string ShadeEn, string ShadeAr);

    /// <summary>A published single-variant product created through the admin API, so tests never mutate seeded rows.</summary>
    protected async Task<TestProduct> CreateProductAsync(
        ApiSession admin, decimal price = 200m, int stock = 20, string brand = "Luma Signature")
    {
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var sku = $"CA-{suffix}".ToUpperInvariant();
        var nameEn = $"Snapshot Lipstick {suffix}";
        const string nameAr = "أحمر شفاه للاختبار";
        const string shadeEn = "Ruby Test";
        const string shadeAr = "ياقوتي";

        await admin.RefreshCsrfAsync();
        var create = await admin.SendAsync(HttpMethod.Post, "/api/v1/admin/products", new
        {
            name = new { en = nameEn, ar = nameAr },
            brandId = await BrandKeyAsync(brand),
            categoryId = await CategoryKeyAsync("makeup"),
            subCategory = "Lipstick",
            description = new { en = "Original description", ar = "وصف أصلي" },
            ingredients = new { en = "Wax", ar = "شمع" },
            howToUse = new { en = "Apply", ar = "ضع" },
            price,
            originalPrice = (decimal?)null,
            rating = 0m,
            reviewsCount = 0,
            images = new[] { "https://example.com/original.jpg" },
            skinType = new[] { "all" },
            finish = (string?)null,
            coverage = (string?)null,
            shadeFamily = (string?)null,
            isFeatured = false,
            isNewArrival = false,
            isBestSeller = false,
            status = "published",
            variants = new[]
            {
                new
                {
                    id = (string?)null,
                    sku,
                    shadeName = new { en = shadeEn, ar = shadeAr },
                    shadeHex = "#7E3F50",
                    size = "3.8g",
                    price,
                    stock,
                    isActive = true
                }
            }
        });

        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var product = (await ApiSession.ReadJsonAsync(create))["product"]!;
        return new TestProduct(
            product["id"]!.GetValue<string>(),
            product["variants"]![0]!["id"]!.GetValue<string>(),
            sku,
            nameEn,
            nameAr,
            shadeEn,
            shadeAr);
    }

    /// <summary>Reads the product through the admin API, lets the caller mutate it, and PUTs it back.</summary>
    protected async Task<HttpResponseMessage> EditProductAsync(
        ApiSession admin, string productId, Action<JsonNode> mutate)
    {
        var read = await admin.Client.GetAsync($"/api/v1/admin/products/{productId}");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        var product = (await ApiSession.ReadJsonAsync(read))["product"]!;
        mutate(product);

        await admin.RefreshCsrfAsync();
        return await admin.SendAsync(HttpMethod.Put, $"/api/v1/admin/products/{productId}", product);
    }

    protected async Task SetVariantPriceAsync(ApiSession admin, TestProduct product, decimal price)
    {
        var response = await EditProductAsync(admin, product.ProductId, node =>
        {
            node["price"] = price;
            node["variants"]![0]!["price"] = price;
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    protected static string NewCouponCode() => $"CA{Guid.NewGuid():N}"[..14].ToUpperInvariant();

    /// <summary>Quotes and places one order for the session; asserts 201 and returns the <c>order</c> object.</summary>
    protected async Task<JsonNode> PlaceOrderOkAsync(
        ApiSession session, (string VariantId, int Quantity)[] items, string? coupon = null, string? key = null)
    {
        var quote = await session.QuoteAsync(items, coupon);
        var response = await session.PlaceOrderAsync(
            quote["quoteToken"]!.GetValue<string>(), key ?? NewIdempotencyKey(), items, coupon);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await ApiSession.ReadJsonAsync(response))["order"]!;
    }

    /// <summary>Sends a request with an explicit (possibly stale) CSRF header value instead of the session's own.</summary>
    protected static async Task<HttpResponseMessage> SendWithCsrfAsync(
        ApiSession session, HttpMethod method, string path, string csrfToken, object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = new StringContent(
                System.Text.Json.JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        }

        request.Headers.TryAddWithoutValidation("X-XSRF-TOKEN", csrfToken);
        return await session.Client.SendAsync(request);
    }

    /// <summary>A client that never stores cookies: the caller supplies (or omits) the Cookie header itself.</summary>
    protected HttpClient NewCookielessClient() => Fixture.CreateClient(new WebApplicationFactoryClientOptions
    {
        HandleCookies = false,
        AllowAutoRedirect = false
    });

    protected static async Task<string> ErrorCodeOfAsync(HttpResponseMessage response) =>
        (await ApiSession.ReadJsonAsync(response))["errorCode"]!.GetValue<string>();
}
