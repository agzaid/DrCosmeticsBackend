using System.Net;
using System.Text.Json.Nodes;

namespace LumaBeauty.IntegrationTests;

/// <summary>A-32, A-33, A-34: admin product lifecycle against the real API and database.</summary>
public sealed class AdminProductTests : AdminTestBase
{
    public AdminProductTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private async Task<JsonNode> PublicProductAsync(string productId)
    {
        var response = await NewSession().Client.GetAsync($"/api/v1/products/{productId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ApiSession.ReadJsonAsync(response))["product"]!;
    }

    private async Task<JsonNode> AdminProductAsync(ApiSession admin, string productId)
    {
        var response = await admin.Client.GetAsync($"/api/v1/admin/products/{productId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ApiSession.ReadJsonAsync(response))["product"]!;
    }

    private static JsonNode VariantBySku(JsonNode product, string sku) =>
        product["variants"]!.AsArray().Single(variant => variant!["sku"]!.GetValue<string>() == sku)!;

    private async Task<int> PublicSearchTotalAsync(string term)
    {
        var response = await NewSession().Client.GetAsync($"/api/v1/products?search={Uri.EscapeDataString(term)}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ApiSession.ReadJsonAsync(response))["total"]!.GetValue<int>();
    }

    private async Task<int> AdminSearchTotalAsync(ApiSession admin, string term)
    {
        var response = await admin.Client.GetAsync(
            $"/api/v1/admin/products?status=all&search={Uri.EscapeDataString(term)}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ApiSession.ReadJsonAsync(response))["total"]!.GetValue<int>();
    }

    // ---------------------------------------------------------------- A-32

    [Fact]
    public async Task Created_product_has_exactly_one_default_variant_and_is_publicly_purchasable()
    {
        var admin = await NewAdminAsync();
        var name = UniqueName("Default Variant Gloss");
        var skuInput = "lum-dflt-" + Guid.NewGuid().ToString("N")[..8];

        var response = await admin.SendAsync(
            HttpMethod.Post,
            "/api/v1/admin/products",
            await ProductPayloadAsync(name, "ملمع افتراضي", 150m, new[] { VariantPayload(null, skuInput, 150m, 7) }));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await ApiSession.ReadJsonAsync(response))["product"]!;
        var productId = created["id"]!.GetValue<string>();

        // Exactly one variant, SKU normalised to upper case, stock/price as supplied.
        var createdVariant = Assert.Single(created["variants"]!.AsArray())!;
        var variantId = createdVariant["id"]!.GetValue<string>();
        Assert.Equal(skuInput.ToUpperInvariant(), createdVariant["sku"]!.GetValue<string>());
        Assert.Equal(150m, (decimal)createdVariant["price"]!);
        Assert.Equal(7, createdVariant["stock"]!.GetValue<int>());
        Assert.True(createdVariant["isActive"]!.GetValue<bool>());
        Assert.Equal("published", created["status"]!.GetValue<string>());

        // Public detail shows the same single variant and the bilingual name byte-for-byte.
        var publicProduct = await PublicProductAsync(productId);
        var publicVariant = Assert.Single(publicProduct["variants"]!.AsArray())!;
        Assert.Equal(variantId, publicVariant["id"]!.GetValue<string>());
        Assert.Equal(name, publicProduct["name"]!["en"]!.GetValue<string>());
        Assert.Equal("ملمع افتراضي", publicProduct["name"]!["ar"]!.GetValue<string>());
        Assert.Equal("Luma Signature", publicProduct["brand"]!.GetValue<string>());
        Assert.Equal("makeup", publicProduct["category"]!.GetValue<string>());

        // Public list/search finds it exactly once.
        var list = await NewSession().Client.GetAsync($"/api/v1/products?search={Uri.EscapeDataString(name)}");
        var listBody = await ApiSession.ReadJsonAsync(list);
        Assert.Equal(1, listBody["total"]!.GetValue<int>());
        Assert.Equal(productId, listBody["products"]![0]!["id"]!.GetValue<string>());

        // Purchasable: quote and order succeed, stock moves 7 -> 6, total = price + 50 delivery.
        var buyerItems = new[] { (variantId, 1) };
        var (buyer, _) = await NewLoggedInSessionAsync();
        var quote = await buyer.QuoteAsync(buyerItems);
        Assert.Empty(quote["quote"]!["issues"]!.AsArray());
        Assert.Equal(150m, (decimal)quote["quote"]!["subtotal"]!);
        Assert.Equal(200m, (decimal)quote["quote"]!["total"]!);

        var order = await buyer.PlaceOrderAsync(
            quote["quoteToken"]!.GetValue<string>(), NewIdempotencyKey(), buyerItems);
        Assert.Equal(HttpStatusCode.Created, order.StatusCode);
        var orderBody = (await ApiSession.ReadJsonAsync(order))["order"]!;
        Assert.Equal(200m, (decimal)orderBody["total"]!);
        Assert.Equal(variantId, orderBody["items"]![0]!["variantId"]!.GetValue<string>());
        Assert.Equal(6, await StockOfAsync(variantId));
    }

    // ---------------------------------------------------------------- A-33

    [Fact]
    public async Task Duplicate_sku_is_rejected_case_insensitively_and_creates_nothing()
    {
        var admin = await NewAdminAsync();
        var sku = UniqueSku();
        await CreateProductAsync(admin, UniqueName("First Owner"), 100m, VariantPayload(null, sku, 100m, 3));

        var secondName = UniqueName("Second Claimant");
        var response = await admin.SendAsync(
            HttpMethod.Post,
            "/api/v1/admin/products",
            await ProductPayloadAsync(secondName, "منتج ثان", 100m, new[] { VariantPayload(null, sku.ToLowerInvariant(), 100m, 3) }));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("SkuAlreadyExists", ErrorCodeOf(await ApiSession.ReadJsonAsync(response)));
        Assert.Equal(0, await AdminSearchTotalAsync(admin, secondName));
        Assert.Equal(1, await ScalarAsync<int>("SELECT COUNT(*) FROM ProductVariants WHERE Sku = @sku", ("@sku", sku)));
    }

    [Fact]
    public async Task Duplicate_sku_inside_one_payload_is_rejected_on_the_second_variant()
    {
        var admin = await NewAdminAsync();
        var sku = UniqueSku();
        var name = UniqueName("Twin Sku");

        var response = await admin.SendAsync(
            HttpMethod.Post,
            "/api/v1/admin/products",
            await ProductPayloadAsync(
                name,
                "توأم",
                100m,
                new[] { VariantPayload(null, sku, 100m, 3), VariantPayload(null, sku.ToLowerInvariant(), 100m, 3) }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await ApiSession.ReadJsonAsync(response);
        Assert.Equal("ValidationFailed", ErrorCodeOf(body));
        Assert.NotNull(body["errors"]!["variants[1].sku"]);
        Assert.Null(body["errors"]!["variants[0].sku"]);
        Assert.Equal(0, await AdminSearchTotalAsync(admin, name));
    }

    /// <summary>
    /// A SKU is the shop's own code and no shopper ever reads it, so the form may leave it blank: one is minted on
    /// create, and on edit a blank box keeps the code the variant already carries.
    /// </summary>
    [Fact]
    public async Task A_blank_sku_is_minted_on_create_and_leaves_an_existing_one_alone_on_edit()
    {
        var admin = await NewAdminAsync();
        var name = UniqueName("No Sku Typed");

        var response = await admin.SendAsync(
            HttpMethod.Post,
            "/api/v1/admin/products",
            await ProductPayloadAsync(name, "بدون رمز", 100m, new[] { VariantPayload(null, "   ", 100m, 3) }));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await ApiSession.ReadJsonAsync(response))["product"]!;
        var productId = created["id"]!.GetValue<string>();
        var variantId = created["variants"]![0]!["id"]!.GetValue<string>();
        var minted = created["variants"]![0]!["sku"]!.GetValue<string>();
        Assert.Matches("^SKU-[0-9A-F]{32}$", minted);

        // Saving again with the box still blank keeps that code; a new variant with no code is given one of its own.
        var edit = await admin.SendAsync(
            HttpMethod.Put,
            $"/api/v1/admin/products/{productId}",
            await ProductPayloadAsync(
                name, "بدون رمز", 100m,
                new[]
                {
                    VariantPayload(variantId, string.Empty, 100m, 3),
                    VariantPayload(null, string.Empty, 120m, 2)
                }));

        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        var skus = SkusOf(await AdminProductAsync(admin, productId));
        Assert.Equal(minted, skus[0]);
        Assert.Matches("^SKU-[0-9A-F]{32}$", skus[1]);
        Assert.NotEqual(skus[0], skus[1]);
    }

    [Theory]
    [InlineData("brandId", "No Such Brand")]
    [InlineData("categoryId", "no-such-category")]
    public async Task Unknown_brand_or_category_is_a_400_on_that_field_and_creates_nothing(string field, string value)
    {
        var admin = await NewAdminAsync();
        var name = UniqueName("Unknown Reference");
        var brandId = field == "brandId" ? value : await BrandKeyAsync("Luma Signature");
        var categoryId = field == "categoryId" ? value : await CategoryKeyAsync("makeup");

        var response = await admin.SendAsync(
            HttpMethod.Post,
            "/api/v1/admin/products",
            ProductPayload(
                name, "مرجع مجهول", 100m, new[] { VariantPayload(null, UniqueSku(), 100m, 3) }, brandId, categoryId));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await ApiSession.ReadJsonAsync(response);

        // admin.json: an unknown brand or category is a 400 ValidationFailed on that field.
        Assert.Equal("ValidationFailed", ErrorCodeOf(body));
        Assert.NotNull(body["errors"]![field]);
        Assert.Equal(0, await AdminSearchTotalAsync(admin, name));
    }

    /// <summary>
    /// A product is saved against the brand's key. The two spellings a person reads — the brand's name and the slug
    /// the storefront links to — identify nothing any more, and each is refused on the brandId field.
    /// </summary>
    [Theory]
    [InlineData("Luma Signature")]
    [InlineData("luma-signature")]
    public async Task Brand_resolves_by_key_only(string spelling)
    {
        var admin = await NewAdminAsync();

        var byKey = await CreateProductAsync(
            admin, UniqueName("By Key"), 100m, VariantPayload(null, UniqueSku(), 100m, 1));
        Assert.Equal(await BrandKeyAsync("Luma Signature"), byKey["brandId"]!.GetValue<string>());
        Assert.Equal("Luma Signature", byKey["brand"]!.GetValue<string>());

        var name = UniqueName("By Spelling");
        var response = await admin.SendAsync(
            HttpMethod.Post,
            "/api/v1/admin/products",
            ProductPayload(
                name, "بالاسم", 100m, new[] { VariantPayload(null, UniqueSku(), 100m, 1) },
                spelling, await CategoryKeyAsync("makeup")));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await ApiSession.ReadJsonAsync(response);
        Assert.Equal("ValidationFailed", ErrorCodeOf(body));
        Assert.NotNull(body["errors"]!["brandId"]);
        Assert.Equal(0, await AdminSearchTotalAsync(admin, name));
    }

    [Fact]
    public async Task Put_without_a_variant_preserves_it_and_updates_the_ones_supplied()
    {
        var admin = await NewAdminAsync();
        var skuA = UniqueSku();
        var skuB = UniqueSku();
        var name = UniqueName("Preserve Variants");
        var created = await CreateProductAsync(
            admin, name, 100m,
            VariantPayload(null, skuA, 100m, 10),
            VariantPayload(null, skuB, 120m, 4, size: "15ml"));
        var productId = created["id"]!.GetValue<string>();
        var variantA = VariantBySku(created, skuA);
        var variantB = VariantBySku(created, skuB);
        var variantAId = variantA["id"]!.GetValue<string>();
        var variantBId = variantB["id"]!.GetValue<string>();

        var renamed = name + " Renamed";
        var response = await admin.SendAsync(
            HttpMethod.Put,
            $"/api/v1/admin/products/{productId}",
            await ProductPayloadAsync(
                renamed, "اسم جديد", 175m,
                new[] { VariantPayload(variantAId, skuA, 175m, 10) }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // Persistence read back through the admin API, not only the PUT response.
        var stored = await AdminProductAsync(admin, productId);
        Assert.Equal(renamed, stored["name"]!["en"]!.GetValue<string>());
        Assert.Equal("اسم جديد", stored["name"]!["ar"]!.GetValue<string>());
        Assert.Equal(2, stored["variants"]!.AsArray().Count);

        var storedA = VariantBySku(stored, skuA);
        Assert.Equal(variantAId, storedA["id"]!.GetValue<string>());
        Assert.Equal(175m, (decimal)storedA["price"]!);
        Assert.Equal(10, storedA["stock"]!.GetValue<int>());

        var storedB = VariantBySku(stored, skuB);
        Assert.Equal(variantBId, storedB["id"]!.GetValue<string>());
        Assert.Equal(120m, (decimal)storedB["price"]!);
        Assert.Equal(4, storedB["stock"]!.GetValue<int>());
        Assert.Equal("15ml", storedB["size"]!.GetValue<string>());
        Assert.True(storedB["isActive"]!.GetValue<bool>());

        // The preserved variant is still purchasable.
        Assert.Equal(2, (await PublicProductAsync(productId))["variants"]!.AsArray().Count);
        Assert.Equal(4, await StockOfAsync(variantBId));
    }

    [Fact]
    public async Task Put_adds_a_new_variant_without_an_id_and_keeps_the_existing_one()
    {
        var admin = await NewAdminAsync();
        var existingSku = UniqueSku();
        var addedSku = UniqueSku();
        var name = UniqueName("Grow Variants");
        var created = await CreateProductAsync(admin, name, 100m, VariantPayload(null, existingSku, 100m, 5));
        var productId = created["id"]!.GetValue<string>();
        var existingId = created["variants"]![0]!["id"]!.GetValue<string>();

        var response = await admin.SendAsync(
            HttpMethod.Put,
            $"/api/v1/admin/products/{productId}",
            await ProductPayloadAsync(
                name, "نمو", 100m,
                new[]
                {
                    VariantPayload(existingId, existingSku, 100m, 5),
                    VariantPayload(null, addedSku, 130m, 9)
                }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var stored = await AdminProductAsync(admin, productId);
        Assert.Equal(2, stored["variants"]!.AsArray().Count);
        Assert.Equal(existingId, VariantBySku(stored, existingSku)["id"]!.GetValue<string>());
        Assert.Equal(9, VariantBySku(stored, addedSku)["stock"]!.GetValue<int>());
        Assert.Equal(130m, (decimal)VariantBySku(stored, addedSku)["price"]!);
    }

    [Fact]
    public async Task Variants_come_back_in_the_order_the_administrator_listed_them_and_added_ones_follow()
    {
        var admin = await NewAdminAsync();
        var skus = Enumerable.Range(0, 6).Select(_ => UniqueSku()).ToArray();
        var name = UniqueName("Ordered Variants");
        var created = await CreateProductAsync(
            admin, name, 100m,
            skus.Select((sku, index) => VariantPayload(null, sku, 100m + index, 5)).ToArray());
        var productId = created["id"]!.GetValue<string>();

        // Variant ids are random, so only a stored position can reproduce the listed order.
        Assert.Equal(skus, SkusOf(await AdminProductAsync(admin, productId)));
        Assert.Equal(skus, SkusOf(await PublicProductAsync(productId)));

        var existing = (await AdminProductAsync(admin, productId))["variants"]!.AsArray()
            .Select(variant => variant!["id"]!.GetValue<string>())
            .ToArray();
        var added = UniqueSku();
        var response = await admin.SendAsync(
            HttpMethod.Put,
            $"/api/v1/admin/products/{productId}",
            await ProductPayloadAsync(
                name, "ترتيب", 100m,
                skus.Select((sku, index) => VariantPayload(existing[index], sku, 100m + index, 5))
                    .Append(VariantPayload(null, added, 150m, 3))
                    .ToArray()));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(skus.Append(added).ToArray(), SkusOf(await AdminProductAsync(admin, productId)));
        Assert.Equal(skus.Append(added).ToArray(), SkusOf(await PublicProductAsync(productId)));
    }

    private static string[] SkusOf(JsonNode product) =>
        product["variants"]!.AsArray().Select(variant => variant!["sku"]!.GetValue<string>()).ToArray();

    [Fact]
    public async Task Put_sets_the_stock_of_an_existing_variant_and_records_it_in_the_ledger()
    {
        var admin = await NewAdminAsync();
        var skuA = UniqueSku();
        var skuB = UniqueSku();
        var name = UniqueName("Stock Through The Form");
        var created = await CreateProductAsync(
            admin, name, 100m,
            VariantPayload(null, skuA, 100m, 10),
            VariantPayload(null, skuB, 100m, 4));
        var productId = created["id"]!.GetValue<string>();
        var variantAId = VariantBySku(created, skuA)["id"]!.GetValue<string>();
        var variantBId = VariantBySku(created, skuB)["id"]!.GetValue<string>();
        var ledgerA = await LedgerHighWaterAsync(variantAId);
        var ledgerB = await LedgerHighWaterAsync(variantBId);

        var response = await admin.SendAsync(
            HttpMethod.Put,
            $"/api/v1/admin/products/{productId}",
            await ProductPayloadAsync(
                name + " Changed", "تغيير", 999m,
                new[]
                {
                    VariantPayload(variantAId, skuA, 100m, 10),
                    VariantPayload(variantBId, skuB, 100m, 40)
                }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // The form sets stock outright and says so in the ledger; the variant it left alone gains no row.
        Assert.Equal(40, await StockOfAsync(variantBId));
        Assert.Equal(10, await StockOfAsync(variantAId));
        Assert.Empty(await LedgerSinceAsync(variantAId, ledgerA));

        var entry = Assert.Single(await LedgerSinceAsync(variantBId, ledgerB));
        Assert.Equal(36, entry.Delta);
        Assert.Equal(4, entry.PreviousStock);
        Assert.Equal(40, entry.NewStock);
        Assert.Equal("Product form", entry.Reason);
        Assert.Null(entry.OrderId);

        var stored = await AdminProductAsync(admin, productId);
        Assert.Equal(name + " Changed", stored["name"]!["en"]!.GetValue<string>());
        Assert.Equal(999m, (decimal)stored["price"]!);
    }

    [Fact]
    public async Task Put_cannot_take_a_sku_owned_by_another_product()
    {
        var admin = await NewAdminAsync();
        var otherSku = UniqueSku();
        await CreateProductAsync(admin, UniqueName("Sku Owner"), 100m, VariantPayload(null, otherSku, 100m, 1));

        var name = UniqueName("Sku Thief");
        var mineSku = UniqueSku();
        var created = await CreateProductAsync(admin, name, 100m, VariantPayload(null, mineSku, 100m, 5));
        var productId = created["id"]!.GetValue<string>();
        var variantId = created["variants"]![0]!["id"]!.GetValue<string>();

        var response = await admin.SendAsync(
            HttpMethod.Put,
            $"/api/v1/admin/products/{productId}",
            await ProductPayloadAsync(name, "لص", 100m, new[] { VariantPayload(variantId, otherSku, 100m, 5) }));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("SkuAlreadyExists", ErrorCodeOf(await ApiSession.ReadJsonAsync(response)));
        Assert.Equal(mineSku, VariantBySku(await AdminProductAsync(admin, productId), mineSku)["sku"]!.GetValue<string>());
    }

    // ---------------------------------------------------------------- A-34

    [Fact]
    public async Task Archived_product_still_resolves_inside_an_old_order_but_is_no_longer_public()
    {
        var admin = await NewAdminAsync();
        var name = UniqueName("Archive After Sale");
        var sku = UniqueSku();
        var created = await CreateProductAsync(admin, name, 200m, VariantPayload(null, sku, 200m, 5));
        var productId = created["id"]!.GetValue<string>();
        var variantId = created["variants"]![0]!["id"]!.GetValue<string>();

        var placed = await PlaceOrderAsync(new[] { (variantId, 2) });
        Assert.Equal(450m, placed.Total);
        Assert.Equal(3, await StockOfAsync(variantId));

        var archive = await admin.SendAsync(HttpMethod.Delete, $"/api/v1/admin/products/{productId}");
        Assert.Equal(HttpStatusCode.OK, archive.StatusCode);

        // The old order still resolves the product and variant exactly as sold.
        var order = await ReadOrderAsync(placed.Buyer, placed.OrderId);
        Assert.Equal("Pending", order["status"]!.GetValue<string>());
        Assert.Equal(450m, (decimal)order["total"]!);
        var line = Assert.Single(order["items"]!.AsArray())!;
        Assert.Equal(productId, line["productId"]!.GetValue<string>());
        Assert.Equal(variantId, line["variantId"]!.GetValue<string>());
        Assert.Equal(sku, line["variantSku"]!.GetValue<string>());
        Assert.Equal(name, line["productName"]!["en"]!.GetValue<string>());
        Assert.Equal("منتج " + name, line["productName"]!["ar"]!.GetValue<string>());
        Assert.Equal("Luma Signature", line["brand"]!.GetValue<string>());
        Assert.Equal(200m, (decimal)line["unitPrice"]!);
        Assert.Equal(2, line["quantity"]!.GetValue<int>());

        // The admin order list resolves it too.
        var adminOrders = await admin.Client.GetAsync(
            $"/api/v1/admin/orders?search={Uri.EscapeDataString(placed.OrderNumber)}");
        var adminOrder = (await ApiSession.ReadJsonAsync(adminOrders))["orders"]![0]!;
        Assert.Equal(productId, adminOrder["items"]![0]!["productId"]!.GetValue<string>());

        // Admin still reads the archived product with its variant; the public surface does not.
        var adminProduct = await AdminProductAsync(admin, productId);
        Assert.Equal("archived", adminProduct["status"]!.GetValue<string>());
        Assert.Equal(variantId, Assert.Single(adminProduct["variants"]!.AsArray())!["id"]!.GetValue<string>());

        var publicRead = await NewSession().Client.GetAsync($"/api/v1/products/{productId}");
        Assert.Equal(HttpStatusCode.NotFound, publicRead.StatusCode);
        Assert.Equal(0, await PublicSearchTotalAsync(name));
        Assert.Equal(1, await AdminSearchTotalAsync(admin, name));

        // And it cannot be newly bought.
        await placed.Buyer.RefreshCsrfAsync();
        var requote = await placed.Buyer.SendAsync(
            HttpMethod.Post,
            "/api/v1/checkout/quote",
            new { items = new[] { new { variantId, quantity = 1 } } });
        Assert.Equal(HttpStatusCode.BadRequest, requote.StatusCode);
        Assert.NotNull((await ApiSession.ReadJsonAsync(requote))["errors"]!["items"]);
    }

    [Fact]
    public async Task Order_for_an_archived_product_can_still_be_cancelled_and_restocks_its_variant()
    {
        var admin = await NewAdminAsync();
        var created = await CreateProductAsync(
            admin, UniqueName("Archive Then Cancel"), 200m, VariantPayload(null, UniqueSku(), 200m, 5));
        var productId = created["id"]!.GetValue<string>();
        var variantId = created["variants"]![0]!["id"]!.GetValue<string>();

        var placed = await PlaceOrderAsync(new[] { (variantId, 2) });
        Assert.Equal(3, await StockOfAsync(variantId));

        await admin.SendAsync(HttpMethod.Delete, $"/api/v1/admin/products/{productId}");

        await placed.Buyer.RefreshCsrfAsync();
        var cancel = await placed.Buyer.SendAsync(HttpMethod.Post, $"/api/v1/orders/{placed.OrderId}/cancel");

        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        Assert.Equal(5, await StockOfAsync(variantId));
        Assert.Equal("Cancelled", (await ReadOrderAsync(placed.Buyer, placed.OrderId))["status"]!.GetValue<string>());
    }
}
