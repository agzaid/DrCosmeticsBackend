using System.Net;
using System.Text.Json.Nodes;

namespace LumaBeauty.IntegrationTests;

/// <summary>A-11 / P14: quantities are validated, never clamped, on both the quote and the order path.</summary>
public sealed class QuoteQuantityTests : CustomerTestBase
{
    private const string QuantityMessage = "Quantity must be a whole number between 1 and 99.";

    public QuoteQuantityTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task Quote_names_the_offending_line_not_the_valid_one()
    {
        var session = NewSession();
        await session.RefreshCsrfAsync();

        var response = await session.SendAsync(
            HttpMethod.Post,
            "/api/v1/checkout/quote",
            JsonNode.Parse("""{"items":[{"variantId":"var-1-1","quantity":2},{"variantId":"var-1-2","quantity":0}]}"""));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await ApiSession.ReadJsonAsync(response);
        Assert.Equal("InvalidQuantity", body["errorCode"]!.GetValue<string>());
        var errors = body["errors"]!.AsObject();
        Assert.NotNull(errors["items[1].quantity"]);
        Assert.Null(errors["items[0].quantity"]);
    }

    [Fact]
    public async Task Quote_rejects_duplicate_lines_that_merge_above_99()
    {
        var session = NewSession();
        await session.RefreshCsrfAsync();

        var response = await session.SendAsync(
            HttpMethod.Post,
            "/api/v1/checkout/quote",
            JsonNode.Parse("""{"items":[{"variantId":"var-1-2","quantity":60},{"variantId":"var-1-2","quantity":60}]}"""));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("InvalidQuantity", await ErrorCodeOfAsync(response));
    }

    [Theory]
    [InlineData("""{"items":[]}""")]
    [InlineData("""{}""")]
    public async Task Quote_of_an_empty_cart_is_rejected(string json)
    {
        var session = NewSession();
        await session.RefreshCsrfAsync();

        var response = await session.SendAsync(HttpMethod.Post, "/api/v1/checkout/quote", JsonNode.Parse(json));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("EmptyCart", await ErrorCodeOfAsync(response));
    }

    [Fact]
    public async Task Quote_keeps_the_requested_quantity_even_above_stock()
    {
        var session = NewSession();

        // 99 is the inclusive upper bound; the seeded variant holds far fewer units.
        var quote = await session.QuoteAsync(new[] { ("var-1-2", 99) });

        var line = quote["quote"]!["lines"]![0]!;
        Assert.Equal(99, line["quantity"]!.GetValue<int>());
        Assert.Equal(37620m, (decimal)line["lineTotal"]!);
        Assert.Contains(
            quote["quote"]!["issues"]!.AsArray(),
            issue => issue!["code"]!.GetValue<string>() == "InsufficientStock"
                && issue["variantId"]!.GetValue<string>() == "var-1-2");
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("100")]
    public async Task Order_placement_rejects_invalid_quantity_without_side_effects(string quantity)
    {
        var (session, _) = await NewLoggedInSessionAsync();
        var token = (await session.QuoteAsync(new[] { ("var-1-2", 1) }))["quoteToken"]!.GetValue<string>();
        var key = NewIdempotencyKey();

        var stockBefore = await StockOfAsync("var-1-2");
        var ordersBefore = await OrderCountAsync();
        var ledgerBefore = await LedgerHighWaterAsync("var-1-2");

        var invalid = await session.SendAsync(
            HttpMethod.Post,
            "/api/v1/orders",
            JsonNode.Parse($$"""
                {
                  "items": [{"variantId":"var-1-2","quantity":{{quantity}}}],
                  "shippingAddress": {"fullName":"Sara Ahmed","mobileNumber":"01012345678","governorate":"Cairo","city":"Nasr City","streetAddress":"12 El-Nasr Street, Apt 4"},
                  "customerEmail": "buyer@example.com",
                  "quoteToken": "{{token}}"
                }
                """),
            key);

        // Side effects first: whatever the error shape, a rejected quantity must change nothing.
        Assert.Equal(stockBefore, await StockOfAsync("var-1-2"));
        Assert.Equal(ordersBefore, await OrderCountAsync());
        Assert.Equal(ledgerBefore, await LedgerHighWaterAsync("var-1-2"));

        // The rejected attempt must not burn the idempotency key: the same key still places the real order.
        var valid = await session.PlaceOrderAsync(token, key, new[] { ("var-1-2", 1) });
        Assert.Equal(HttpStatusCode.Created, valid.StatusCode);
        Assert.False((await ApiSession.ReadJsonAsync(valid))["isDuplicate"]!.GetValue<bool>());
        Assert.Equal(stockBefore - 1, await StockOfAsync("var-1-2"));

        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var body = await ApiSession.ReadJsonAsync(invalid);
        Assert.Equal("InvalidQuantity", body["errorCode"]!.GetValue<string>());
        Assert.Equal(QuantityMessage, body["errors"]!["items[0].quantity"]![0]!.GetValue<string>());
    }

    [Fact]
    public async Task Order_placement_of_an_empty_cart_is_rejected()
    {
        var (session, _) = await NewLoggedInSessionAsync();
        var token = (await session.QuoteAsync(new[] { ("var-1-2", 1) }))["quoteToken"]!.GetValue<string>();
        var ordersBefore = await OrderCountAsync();

        var response = await session.PlaceOrderAsync(token, NewIdempotencyKey(), Array.Empty<(string, int)>());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("EmptyCart", await ErrorCodeOfAsync(response));
        Assert.Equal(ordersBefore, await OrderCountAsync());
    }
}
