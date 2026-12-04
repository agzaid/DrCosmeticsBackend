using System.Net;
using System.Text.Json.Nodes;
using LumaBeauty.Domain.Catalog;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// A-07 / PM-3: product detail exposes every variant, and variant selection at quote and at order placement
/// rejects unknown variants, inactive variants and archived products with "no longer available" without side effects.
/// </summary>
public sealed class CatalogProductDetailTests : CatalogTestBase
{
    public CatalogProductDetailTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    /// <summary>A published product with a red (200), a blue (260) and an inactive green (150) variant.</summary>
    private async Task<(string ProductId, string Red, string Blue, string Green)> AddShadeProductAsync()
    {
        var id = "det-" + Guid.NewGuid().ToString("N")[..10];
        await AddProductsAsync(new[]
        {
            new ProductSpec
            {
                Id = id,
                NameEn = "Detail Lipstick",
                NameAr = "أحمر شفاه التفاصيل",
                Price = 200m,
                Variants = new[]
                {
                    new VariantSpec($"{id}-a", $"DET-{id}-A".ToUpperInvariant(), 200m, 5, ShadeEn: "Red", ShadeAr: "أحمر"),
                    new VariantSpec($"{id}-b", $"DET-{id}-B".ToUpperInvariant(), 260m, 5, ShadeEn: "Blue", ShadeAr: "أزرق"),
                    new VariantSpec($"{id}-c", $"DET-{id}-C".ToUpperInvariant(), 150m, 7, IsActive: false, ShadeEn: "Green", ShadeAr: "أخضر")
                }
            }
        });

        return (id, $"{id}-a", $"{id}-b", $"{id}-c");
    }

    private async Task<HttpResponseMessage> QuoteRawAsync(ApiSession session, params (string VariantId, int Quantity)[] items)
    {
        await session.RefreshCsrfAsync();
        return await session.SendAsync(
            HttpMethod.Post,
            "/api/v1/checkout/quote",
            new { items = items.Select(item => new { variantId = item.VariantId, quantity = item.Quantity }).ToArray() });
    }

    /// <summary>A 400 ValidationFailed that names exactly the given variants as the ones that cannot be bought.</summary>
    private static async Task AssertUnavailableAsync(HttpResponseMessage response, params string[] expectedVariantIds)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"expected 400, got {(int)response.StatusCode}: {text}");

        var body = JsonNode.Parse(text)!;
        Assert.Equal("ValidationFailed", body["errorCode"]!.GetValue<string>());
        Assert.Equal(
            expectedVariantIds.OrderBy(id => id, StringComparer.Ordinal),
            body["context"]!["unavailableVariantIds"]!.AsArray()
                .Select(id => id!.GetValue<string>())
                .OrderBy(id => id, StringComparer.Ordinal));
    }

    [Fact]
    public async Task Public_detail_returns_every_variant_with_its_own_price_stock_and_activity()
    {
        var (id, red, blue, green) = await AddShadeProductAsync();

        var body = await GetJsonOkAsync(NewSession(), $"/api/v1/products/{id}");
        var product = body["product"]!;

        Assert.Equal(id, product["id"]!.GetValue<string>());
        Assert.Equal("أحمر شفاه التفاصيل", product["name"]!["ar"]!.GetValue<string>());
        Assert.Equal("published", product["status"]!.GetValue<string>());

        var variants = product["variants"]!.AsArray();
        Assert.Equal(new[] { red, blue, green }, variants.Select(v => v!["id"]!.GetValue<string>()));

        Assert.Equal(200m, (decimal)variants[0]!["price"]!);
        Assert.Equal(5, variants[0]!["stock"]!.GetValue<int>());
        Assert.True(variants[0]!["isActive"]!.GetValue<bool>());
        Assert.Equal("Red", variants[0]!["shadeName"]!["en"]!.GetValue<string>());

        Assert.Equal(260m, (decimal)variants[1]!["price"]!);
        Assert.Equal("أزرق", variants[1]!["shadeName"]!["ar"]!.GetValue<string>());

        // The inactive shade is still described (so the UI can show it as unavailable) but flagged.
        Assert.Equal(150m, (decimal)variants[2]!["price"]!);
        Assert.Equal(7, variants[2]!["stock"]!.GetValue<int>());
        Assert.False(variants[2]!["isActive"]!.GetValue<bool>());
        Assert.Equal($"DET-{id}-C".ToUpperInvariant(), variants[2]!["sku"]!.GetValue<string>());
    }

    [Fact]
    public async Task Admin_detail_returns_the_same_variants_and_unknown_ids_are_404()
    {
        var (id, red, blue, green) = await AddShadeProductAsync();
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);

        var body = await GetJsonOkAsync(admin, $"/api/v1/admin/products/{id}");

        Assert.Equal(
            new[] { red, blue, green },
            body["product"]!["variants"]!.AsArray().Select(v => v!["id"]!.GetValue<string>()));
        Assert.False(body["product"]!["variants"]![2]!["isActive"]!.GetValue<bool>());

        var missing = await NewSession().Client.GetAsync("/api/v1/products/det-does-not-exist");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("NotFound", (await ApiSession.ReadJsonAsync(missing))["errorCode"]!.GetValue<string>());

        var adminMissing = await admin.Client.GetAsync("/api/v1/admin/products/det-does-not-exist");
        Assert.Equal(HttpStatusCode.NotFound, adminMissing.StatusCode);
    }

    [Fact]
    public async Task Archived_product_detail_is_404_publicly_but_readable_by_admin_with_all_variants()
    {
        var (id, red, _, _) = await AddShadeProductAsync();
        await ExecuteSqlAsync("UPDATE Products SET Status = 'Archived' WHERE Id = @id", ("@id", id));
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);

        var publicRead = await NewSession().Client.GetAsync($"/api/v1/products/{id}");
        Assert.Equal(HttpStatusCode.NotFound, publicRead.StatusCode);

        var adminBody = await GetJsonOkAsync(admin, $"/api/v1/admin/products/{id}");
        Assert.Equal("archived", adminBody["product"]!["status"]!.GetValue<string>());
        Assert.Equal(3, adminBody["product"]!["variants"]!.AsArray().Count);
        Assert.Equal(red, adminBody["product"]!["variants"]![0]!["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task Quote_prices_the_selected_variant_not_the_product_price()
    {
        var (id, _, blue, _) = await AddShadeProductAsync();
        var stockBefore = await StockOfAsync(blue);

        var response = await QuoteRawAsync(NewSession(), (blue, 2));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var quote = (await ApiSession.ReadJsonAsync(response))["quote"]!;
        var line = quote["lines"]![0]!;
        Assert.Equal(blue, line["variantId"]!.GetValue<string>());
        Assert.Equal(id, line["productId"]!.GetValue<string>());
        Assert.Equal(260m, (decimal)line["unitPrice"]!);
        Assert.Equal(520m, (decimal)line["lineTotal"]!);
        Assert.Equal($"DET-{id}-B".ToUpperInvariant(), line["variantSku"]!.GetValue<string>());
        Assert.Equal("Blue", line["shadeName"]!["en"]!.GetValue<string>());
        Assert.Equal(520m, (decimal)quote["subtotal"]!);

        // Quoting never reserves stock.
        Assert.Equal(stockBefore, await StockOfAsync(blue));
    }

    [Fact]
    public async Task Quote_rejects_an_unknown_variant()
    {
        await AssertUnavailableAsync(await QuoteRawAsync(NewSession(), ("det-ghost-variant", 1)), "det-ghost-variant");
    }

    [Fact]
    public async Task Quote_rejects_an_inactive_variant_of_a_published_product()
    {
        var (_, red, _, green) = await AddShadeProductAsync();

        await AssertUnavailableAsync(await QuoteRawAsync(NewSession(), (green, 1)), green);

        // The active sibling of the same product is still purchasable.
        Assert.Equal(HttpStatusCode.OK, (await QuoteRawAsync(NewSession(), (red, 1))).StatusCode);
    }

    [Fact]
    public async Task Quote_rejects_an_active_variant_of_an_archived_product()
    {
        var (id, red, _, _) = await AddShadeProductAsync();
        await ExecuteSqlAsync("UPDATE Products SET Status = 'Archived' WHERE Id = @id", ("@id", id));

        await AssertUnavailableAsync(await QuoteRawAsync(NewSession(), (red, 1)), red);
    }

    [Fact]
    public async Task Quote_is_all_or_nothing_when_one_line_is_unavailable()
    {
        var (_, red, _, green) = await AddShadeProductAsync();

        var response = await QuoteRawAsync(NewSession(), (red, 1), (green, 1));

        await AssertUnavailableAsync(response, green);
        Assert.Null((await ApiSession.ReadJsonAsync(response))["quoteToken"]);
    }

    [Fact]
    public async Task Order_placement_rejects_a_variant_deactivated_after_quoting_and_leaves_no_side_effects()
    {
        var (_, red, blue, _) = await AddShadeProductAsync();
        var (session, _) = await NewLoggedInSessionAsync();
        var token = (await session.QuoteAsync(new[] { (red, 1), (blue, 1) }))["quoteToken"]!.GetValue<string>();
        var key = NewIdempotencyKey();

        await ExecuteSqlAsync("UPDATE ProductVariants SET IsActive = 0 WHERE Id = @id", ("@id", red));
        var orders = await OrderCountAsync();
        var redStock = await StockOfAsync(red);
        var blueStock = await StockOfAsync(blue);
        var redLedger = await LedgerHighWaterAsync(red);
        var blueLedger = await LedgerHighWaterAsync(blue);

        var rejected = await session.PlaceOrderAsync(token, key, new[] { (red, 1), (blue, 1) });

        await AssertUnavailableAsync(rejected, red);
        Assert.Equal(orders, await OrderCountAsync());
        Assert.Equal(redStock, await StockOfAsync(red));
        Assert.Equal(blueStock, await StockOfAsync(blue)); // the valid line was not deducted either
        Assert.Empty(await LedgerSinceAsync(red, redLedger));
        Assert.Empty(await LedgerSinceAsync(blue, blueLedger));

        // The failed attempt released its idempotency reservation: once the variant is back the same key succeeds.
        await ExecuteSqlAsync("UPDATE ProductVariants SET IsActive = 1 WHERE Id = @id", ("@id", red));
        var retry = await session.PlaceOrderAsync(token, key, new[] { (red, 1), (blue, 1) });
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        Assert.False((await ApiSession.ReadJsonAsync(retry))["isDuplicate"]!.GetValue<bool>());
        Assert.Equal(redStock - 1, await StockOfAsync(red));
        Assert.Equal(blueStock - 1, await StockOfAsync(blue));
    }

    [Fact]
    public async Task Order_placement_rejects_a_product_archived_after_quoting_and_leaves_no_side_effects()
    {
        var (id, red, _, _) = await AddShadeProductAsync();
        var (session, _) = await NewLoggedInSessionAsync();
        var token = (await session.QuoteAsync(new[] { (red, 2) }))["quoteToken"]!.GetValue<string>();
        var key = NewIdempotencyKey();

        await ExecuteSqlAsync("UPDATE Products SET Status = 'Archived' WHERE Id = @id", ("@id", id));
        var orders = await OrderCountAsync();
        var stock = await StockOfAsync(red);

        var rejected = await session.PlaceOrderAsync(token, key, new[] { (red, 2) });

        await AssertUnavailableAsync(rejected, red);
        Assert.Equal(orders, await OrderCountAsync());
        Assert.Equal(stock, await StockOfAsync(red));

        await ExecuteSqlAsync("UPDATE Products SET Status = 'Published' WHERE Id = @id", ("@id", id));
        var retry = await session.PlaceOrderAsync(token, key, new[] { (red, 2) });
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        Assert.Equal(stock - 2, await StockOfAsync(red));
    }

    [Fact]
    public async Task Order_placement_rejects_an_unknown_variant_even_with_a_valid_quote_token()
    {
        var (_, red, _, _) = await AddShadeProductAsync();
        var (session, _) = await NewLoggedInSessionAsync();
        var token = (await session.QuoteAsync(new[] { (red, 1) }))["quoteToken"]!.GetValue<string>();
        var orders = await OrderCountAsync();
        var stock = await StockOfAsync(red);

        var rejected = await session.PlaceOrderAsync(token, NewIdempotencyKey(), new[] { ("det-ghost-variant", 1) });

        await AssertUnavailableAsync(rejected, "det-ghost-variant");
        Assert.Equal(orders, await OrderCountAsync());
        Assert.Equal(stock, await StockOfAsync(red));
    }

    [Fact]
    public async Task Order_placement_rejects_an_inactive_variant_even_when_the_quote_was_taken_while_it_was_active()
    {
        var (_, red, blue, green) = await AddShadeProductAsync();
        var (session, _) = await NewLoggedInSessionAsync();

        // A quote for the *active* shade, then an order that swaps in the inactive shade of the same product.
        var token = (await session.QuoteAsync(new[] { (blue, 1) }))["quoteToken"]!.GetValue<string>();
        var orders = await OrderCountAsync();
        var greenStock = await StockOfAsync(green);

        var rejected = await session.PlaceOrderAsync(token, NewIdempotencyKey(), new[] { (green, 1) });

        await AssertUnavailableAsync(rejected, green);
        Assert.Equal(orders, await OrderCountAsync());
        Assert.Equal(greenStock, await StockOfAsync(green));
        Assert.Equal(5, await StockOfAsync(red));
    }
}
