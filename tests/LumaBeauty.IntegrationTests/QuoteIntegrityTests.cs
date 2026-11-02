using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace LumaBeauty.IntegrationTests;

/// <summary>A-13 (client-supplied money is ignored, forged tokens rejected) and A-20 / XC-1 (changed price).</summary>
public sealed class QuoteIntegrityTests : CustomerTestBase
{
    public QuoteIntegrityTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromBase64Url(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        padded += (padded.Length % 4) switch { 2 => "==", 3 => "=", _ => string.Empty };
        return Convert.FromBase64String(padded);
    }

    private static JsonNode OrderBody(string token, string quantity = "1", string extraLineFields = "", string extraTopFields = "") =>
        JsonNode.Parse($$"""
            {
              "items": [{"variantId":"var-1-2","quantity":{{quantity}}{{extraLineFields}}}],
              "shippingAddress": {"fullName":"Sara Ahmed","mobileNumber":"01012345678","governorate":"Cairo","city":"Nasr City","streetAddress":"12 El-Nasr Street, Apt 4"},
              "customerEmail": "buyer@example.com",
              {{extraTopFields}}
              "quoteToken": "{{token}}"
            }
            """)!;

    [Fact]
    public async Task Quote_ignores_client_supplied_prices_and_totals()
    {
        var session = NewSession();
        await session.RefreshCsrfAsync();

        var response = await session.SendAsync(
            HttpMethod.Post,
            "/api/v1/checkout/quote",
            JsonNode.Parse("""
                {
                  "items": [{"variantId":"var-1-2","quantity":2,"unitPrice":1,"price":1,"lineTotal":2}],
                  "subtotal": 2, "discountAmount": 999, "deliveryFee": 0, "total": 2
                }
                """));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var quote = (await ApiSession.ReadJsonAsync(response))["quote"]!;
        Assert.Equal(380m, (decimal)quote["lines"]![0]!["unitPrice"]!);
        Assert.Equal(760m, (decimal)quote["lines"]![0]!["lineTotal"]!);
        Assert.Equal(760m, (decimal)quote["subtotal"]!);
        Assert.Equal(0m, (decimal)quote["discountAmount"]!);
        Assert.Equal(0m, (decimal)quote["deliveryFee"]!);
        Assert.Equal(760m, (decimal)quote["total"]!);
    }

    [Fact]
    public async Task Order_placement_ignores_client_supplied_prices_and_totals()
    {
        var (session, _) = await NewLoggedInSessionAsync();
        var token = (await session.QuoteAsync(new[] { ("var-1-2", 1) }))["quoteToken"]!.GetValue<string>();

        var response = await session.SendAsync(
            HttpMethod.Post,
            "/api/v1/orders",
            OrderBody(
                token,
                extraLineFields: ""","unitPrice":1,"price":1,"lineTotal":1""",
                extraTopFields: "\"subtotal\": 1, \"discountAmount\": 999, \"deliveryFee\": 0, \"total\": 1, \"discountCode\": null,"),
            NewIdempotencyKey());

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var order = (await ApiSession.ReadJsonAsync(response))["order"]!;
        Assert.Equal(380m, (decimal)order["items"]![0]!["unitPrice"]!);
        Assert.Equal(380m, (decimal)order["subtotal"]!);
        Assert.Equal(0m, (decimal)order["discountAmount"]!);
        Assert.Equal(50m, (decimal)order["deliveryFee"]!);
        Assert.Equal(430m, (decimal)order["total"]!);

        var orderId = order["id"]!.GetValue<string>();
        Assert.Equal(
            430m,
            await ScalarAsync<decimal>("SELECT Total FROM Orders WHERE Id = @id", ("@id", orderId)));
        Assert.Equal(
            380m,
            await ScalarAsync<decimal>("SELECT UnitPrice FROM OrderItems WHERE OrderId = @id", ("@id", orderId)));
    }

    [Fact]
    public async Task Tampered_quote_token_payload_is_rejected_and_nothing_is_stored()
    {
        var (session, _) = await NewLoggedInSessionAsync();
        var token = (await session.QuoteAsync(new[] { ("var-1-2", 1) }))["quoteToken"]!.GetValue<string>();

        // Rewrite the signed payload to claim a 1 EGP total while keeping the original signature.
        var parts = token.Split('.');
        var payload = JsonNode.Parse(Encoding.UTF8.GetString(FromBase64Url(parts[1])))!;
        payload["total"] = 1;
        payload["subtotal"] = 1;
        var forged = $"v1.{Base64Url(Encoding.UTF8.GetBytes(payload.ToJsonString()))}.{parts[2]}";

        var stockBefore = await StockOfAsync("var-1-2");
        var ordersBefore = await OrderCountAsync();

        var response = await session.SendAsync(
            HttpMethod.Post, "/api/v1/orders", OrderBody(forged), NewIdempotencyKey());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await ApiSession.ReadJsonAsync(response);
        Assert.Equal("ValidationFailed", body["errorCode"]!.GetValue<string>());
        Assert.NotNull(body["errors"]!["quoteToken"]);
        Assert.Equal(stockBefore, await StockOfAsync("var-1-2"));
        Assert.Equal(ordersBefore, await OrderCountAsync());
    }

    [Fact]
    public async Task Quote_token_signed_with_another_key_is_rejected()
    {
        var (session, _) = await NewLoggedInSessionAsync();
        var token = (await session.QuoteAsync(new[] { ("var-1-2", 1) }))["quoteToken"]!.GetValue<string>();

        var payloadBytes = FromBase64Url(token.Split('.')[1]);
        var foreignSignature = HMACSHA256.HashData(Encoding.UTF8.GetBytes("not-the-server-signing-key"), payloadBytes);
        var forged = $"v1.{Base64Url(payloadBytes)}.{Base64Url(foreignSignature)}";

        var ordersBefore = await OrderCountAsync();
        var response = await session.SendAsync(
            HttpMethod.Post, "/api/v1/orders", OrderBody(forged), NewIdempotencyKey());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.NotNull((await ApiSession.ReadJsonAsync(response))["errors"]!["quoteToken"]);
        Assert.Equal(ordersBefore, await OrderCountAsync());
    }

    [Theory]
    [InlineData("not-a-token")]
    [InlineData("v1.e30.AAAA")]
    [InlineData("")]
    public async Task Missing_or_malformed_quote_token_is_rejected(string token)
    {
        var (session, _) = await NewLoggedInSessionAsync();
        var ordersBefore = await OrderCountAsync();

        var response = await session.SendAsync(
            HttpMethod.Post, "/api/v1/orders", OrderBody(token), NewIdempotencyKey());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.NotNull((await ApiSession.ReadJsonAsync(response))["errors"]!["quoteToken"]);
        Assert.Equal(ordersBefore, await OrderCountAsync());
    }

    [Fact]
    public async Task Price_edit_between_quote_and_placement_returns_quote_changed_without_side_effects()
    {
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);
        var product = await CreateProductAsync(admin, price: 200m, stock: 10);
        var coupon = await CreateCouponAsync(admin, NewCouponCode(), usageLimit: 10, percent: 10m);
        var items = new[] { (product.VariantId, 1) };

        var (buyer, _) = await NewLoggedInSessionAsync();
        var staleQuote = await buyer.QuoteAsync(items, coupon);
        var staleToken = staleQuote["quoteToken"]!.GetValue<string>();
        Assert.Equal(230m, (decimal)staleQuote["quote"]!["total"]!); // 200 - 20 + 50 delivery

        await SetVariantPriceAsync(admin, product, 260m);

        var ordersBefore = await OrderCountAsync();
        var usageBefore = await CouponUsageAsync(coupon);
        var ledgerBefore = await LedgerHighWaterAsync(product.VariantId);
        var key = NewIdempotencyKey();

        var changed = await buyer.PlaceOrderAsync(staleToken, key, items, coupon);

        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        var body = await ApiSession.ReadJsonAsync(changed);
        Assert.Equal("QuoteChanged", body["errorCode"]!.GetValue<string>());
        Assert.Equal(230m, (decimal)body["context"]!["previousTotal"]!);
        Assert.Equal(284m, (decimal)body["context"]!["currentTotal"]!); // 260 - 26 + 50
        Assert.Contains(
            body["context"]!["changedFields"]!.AsArray(),
            field => field!.GetValue<string>() == "lines[0].unitPrice");

        var freshQuote = body["quote"]!;
        Assert.Equal(260m, (decimal)freshQuote["lines"]![0]!["unitPrice"]!);
        Assert.Equal(260m, (decimal)freshQuote["subtotal"]!);
        Assert.Equal(26m, (decimal)freshQuote["discountAmount"]!);
        Assert.Equal(284m, (decimal)freshQuote["total"]!);
        var freshToken = body["quoteToken"]!.GetValue<string>();
        Assert.NotEqual(staleToken, freshToken);

        Assert.Equal(10, await StockOfAsync(product.VariantId));
        Assert.Equal(ordersBefore, await OrderCountAsync());
        Assert.Equal(usageBefore, await CouponUsageAsync(coupon));
        Assert.Equal(ledgerBefore, await LedgerHighWaterAsync(product.VariantId));

        // Explicit acceptance: the same attempt key with the fresh token stores the NEW total.
        var accepted = await buyer.PlaceOrderAsync(freshToken, key, items, coupon);

        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        var order = (await ApiSession.ReadJsonAsync(accepted))["order"]!;
        Assert.Equal(260m, (decimal)order["items"]![0]!["unitPrice"]!);
        Assert.Equal(26m, (decimal)order["discountAmount"]!);
        Assert.Equal(284m, (decimal)order["total"]!);
        var orderId = order["id"]!.GetValue<string>();
        Assert.Equal(284m, await ScalarAsync<decimal>("SELECT Total FROM Orders WHERE Id = @id", ("@id", orderId)));
        Assert.Equal(9, await StockOfAsync(product.VariantId));
        Assert.Equal(usageBefore + 1, await CouponUsageAsync(coupon));
        Assert.Equal(ordersBefore + 1, await OrderCountAsync());
    }

    [Fact]
    public async Task Price_edit_never_confirms_the_stale_total_even_when_the_token_is_replayed()
    {
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);
        var product = await CreateProductAsync(admin, price: 700m, stock: 5);
        var items = new[] { (product.VariantId, 1) };

        var (buyer, _) = await NewLoggedInSessionAsync();
        var staleToken = (await buyer.QuoteAsync(items))["quoteToken"]!.GetValue<string>();
        await SetVariantPriceAsync(admin, product, 100m); // lower price: delivery fee now applies too

        var ordersBefore = await OrderCountAsync();
        var first = await buyer.PlaceOrderAsync(staleToken, NewIdempotencyKey(), items);
        var second = await buyer.PlaceOrderAsync(staleToken, NewIdempotencyKey(), items);

        foreach (var response in new[] { first, second })
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var body = await ApiSession.ReadJsonAsync(response);
            Assert.Equal("QuoteChanged", body["errorCode"]!.GetValue<string>());
            Assert.Equal(700m, (decimal)body["context"]!["previousTotal"]!);
            Assert.Equal(150m, (decimal)body["context"]!["currentTotal"]!); // 100 + 50 delivery
        }

        Assert.Equal(ordersBefore, await OrderCountAsync());
        Assert.Equal(5, await StockOfAsync(product.VariantId));
    }
}
