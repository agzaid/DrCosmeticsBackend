using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using LumaBeauty.Domain.Catalog;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// Arabic / collation acceptance (AR-1 .. AR-6): Arabic text round-trips byte-identically, Arabic search works,
/// the Arabic address survives checkout, names sort linguistically in SQL and page without loss, machine keys
/// (idempotency keys, SKUs) are case-sensitive / normalised as frozen in D-COLLATION.
/// </summary>
public sealed class ArabicCatalogTests : CatalogTestBase
{
    private const string List = "/api/v1/products?";

    // The AR-1 fixture from ACCEPTANCE.md plus shadda, tanween and Arabic-Indic digits.
    private const string NameAr = "أحمر شفاه حريري مخملي";
    private const string DescriptionAr = "مرطّب للشفاه بلمسة حريرية ١٢٣ — خالٍ من العطور";
    private const string IngredientsAr = "زبدة الشيا، زيت الجوجوبا";
    private const string HowToUseAr = "ضعيه على الشفاه صباحًا ومساءً";
    private const string SubCategoryAr = "أحمر شفاه";
    private const string ShadeAr = "وردي مخملي";

    public ArabicCatalogTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private static string NewSku(string prefix) => prefix + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    private static void AssertBytesEqual(string expected, string? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected, actual, StringComparer.Ordinal);
        Assert.Equal(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(actual));
    }

    private static void AssertArabicPayload(
        JsonNode product, string name, string description, string ingredients, string howToUse, string subCategory, string shade)
    {
        AssertBytesEqual(name, product["name"]!["ar"]!.GetValue<string>());
        AssertBytesEqual(description, product["description"]!["ar"]!.GetValue<string>());
        AssertBytesEqual(ingredients, product["ingredients"]!["ar"]!.GetValue<string>());
        AssertBytesEqual(howToUse, product["howToUse"]!["ar"]!.GetValue<string>());
        AssertBytesEqual(subCategory, product["subCategory"]!.GetValue<string>());
        AssertBytesEqual(shade, product["variants"]![0]!["shadeName"]!["ar"]!.GetValue<string>());
    }

    private async Task AssertSqlArabicAsync(
        string productId, string name, string description, string ingredients, string howToUse, string subCategory, string shade)
    {
        var args = new[] { ("@id", (object)productId) };

        AssertBytesEqual(name, await ScalarAsync<string>("SELECT NameAr FROM Products WHERE Id = @id", args));
        AssertBytesEqual(description, await ScalarAsync<string>("SELECT DescriptionAr FROM Products WHERE Id = @id", args));
        AssertBytesEqual(ingredients, await ScalarAsync<string>("SELECT IngredientsAr FROM Products WHERE Id = @id", args));
        AssertBytesEqual(howToUse, await ScalarAsync<string>("SELECT HowToUseAr FROM Products WHERE Id = @id", args));
        AssertBytesEqual(subCategory, await ScalarAsync<string>("SELECT SubCategory FROM Products WHERE Id = @id", args));
        AssertBytesEqual(shade, await ScalarAsync<string>("SELECT TOP 1 ShadeNameAr FROM ProductVariants WHERE ProductId = @id", args));

        // NVARCHAR stores UTF-16: nothing was down-converted to a single-byte code page.
        Assert.Equal(
            Encoding.Unicode.GetByteCount(name),
            await ScalarAsync<int>("SELECT DATALENGTH(NameAr) FROM Products WHERE Id = @id", args));
        Assert.Equal(
            Encoding.Unicode.GetByteCount(description),
            await ScalarAsync<int>("SELECT DATALENGTH(DescriptionAr) FROM Products WHERE Id = @id", args));
    }

    private static Dictionary<string, object?> ArabicOverrides(
        string description, string ingredients, string howToUse, string subCategory) => new()
        {
            ["description"] = new { en = "Moisturising lipstick", ar = description },
            ["ingredients"] = new { en = "Shea butter, jojoba oil", ar = ingredients },
            ["howToUse"] = new { en = "Apply morning and evening", ar = howToUse },
            ["subCategory"] = subCategory
        };

    [Fact]
    public async Task Arabic_text_created_through_the_admin_api_is_read_back_identically_by_every_read_path()
    {
        var (admin, created) = await CreateProductViaAdminAsync(
            null,
            "Velvet Silk Lipstick",
            NameAr,
            new[] { VariantPayload(NewSku("AR1-"), 250m, 5, shadeEn: "Velvet Rose", shadeAr: ShadeAr) },
            ArabicOverrides(DescriptionAr, IngredientsAr, HowToUseAr, SubCategoryAr));
        var id = created["id"]!.GetValue<string>();

        // Response of the create call itself.
        AssertArabicPayload(created, NameAr, DescriptionAr, IngredientsAr, HowToUseAr, SubCategoryAr, ShadeAr);

        // Public detail, admin detail, public list (by id), admin list.
        var session = NewSession();
        AssertArabicPayload(
            (await GetJsonOkAsync(session, $"/api/v1/products/{id}"))["product"]!,
            NameAr, DescriptionAr, IngredientsAr, HowToUseAr, SubCategoryAr, ShadeAr);
        AssertArabicPayload(
            (await GetJsonOkAsync(admin, $"/api/v1/admin/products/{id}"))["product"]!,
            NameAr, DescriptionAr, IngredientsAr, HowToUseAr, SubCategoryAr, ShadeAr);
        AssertArabicPayload(
            (await GetJsonOkAsync(session, List + $"ids={id}"))["products"]![0]!,
            NameAr, DescriptionAr, IngredientsAr, HowToUseAr, SubCategoryAr, ShadeAr);
        AssertArabicPayload(
            (await GetJsonOkAsync(admin, $"/api/v1/admin/products?search={Uri.EscapeDataString(NameAr)}"))["products"]!
                .AsArray().Single(p => p!["id"]!.GetValue<string>() == id)!,
            NameAr, DescriptionAr, IngredientsAr, HowToUseAr, SubCategoryAr, ShadeAr);

        // Straight from SQL Server.
        await AssertSqlArabicAsync(id, NameAr, DescriptionAr, IngredientsAr, HowToUseAr, SubCategoryAr, ShadeAr);
    }

    [Fact]
    public async Task Arabic_text_updated_through_the_admin_api_replaces_the_stored_text_exactly()
    {
        var sku = NewSku("AR1U-");
        var (admin, created) = await CreateProductViaAdminAsync(
            null,
            "Update Probe",
            "منتج أول",
            new[] { VariantPayload(sku, 250m, 5, shadeEn: "First", shadeAr: "الأول") });
        var id = created["id"]!.GetValue<string>();
        var variantId = created["variants"]![0]!["id"]!.GetValue<string>();

        const string newName = "كريم الأساس الحريري ٢٠٢٦";
        const string newShade = "بيج دافئ";
        var overrides = ArabicOverrides(DescriptionAr, IngredientsAr, HowToUseAr, SubCategoryAr);

        await admin.RefreshCsrfAsync();
        var response = await admin.SendAsync(
            HttpMethod.Put,
            $"/api/v1/admin/products/{id}",
            await AdminProductPayloadAsync(
                "Update Probe",
                newName,
                new[] { VariantPayload(sku, 250m, 5, shadeEn: "Warm Beige", shadeAr: newShade, id: variantId) },
                overrides));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        AssertArabicPayload(
            (await GetJsonOkAsync(NewSession(), $"/api/v1/products/{id}"))["product"]!,
            newName, DescriptionAr, IngredientsAr, HowToUseAr, SubCategoryAr, newShade);
        await AssertSqlArabicAsync(id, newName, DescriptionAr, IngredientsAr, HowToUseAr, SubCategoryAr, newShade);
    }

    [Fact]
    public async Task Arabic_search_term_matches_the_product_by_its_arabic_name()
    {
        var (_, created) = await CreateProductViaAdminAsync(
            null, "Velvet Silk Lipstick", NameAr, new[] { VariantPayload(NewSku("AR2-")) });
        var id = created["id"]!.GetValue<string>();
        var decoy = "ar2-decoy-" + Guid.NewGuid().ToString("N")[..6];
        await AddProductsAsync(new[] { new ProductSpec { Id = decoy, NameAr = "مرطب بشرة", NameEn = "Plain moisturiser" } });
        var session = NewSession();

        foreach (var term in new[] { "أحمر", "حريري", "شفاه حريري", NameAr })
        {
            var catalog = await AllProductsAsync(session, List + "sort=newest", 60);
            var expected = IdsOf(catalog.Where(p =>
                    p["name"]!["ar"]!.GetValue<string>().Contains(term, StringComparison.Ordinal)
                    || p["name"]!["en"]!.GetValue<string>().Contains(term, StringComparison.OrdinalIgnoreCase)
                    || p["description"]!["ar"]!.GetValue<string>().Contains(term, StringComparison.Ordinal)
                    || p["description"]!["en"]!.GetValue<string>().Contains(term, StringComparison.OrdinalIgnoreCase)
                    || (p["subCategory"]?.GetValue<string>().Contains(term, StringComparison.Ordinal) ?? false)))
                .OrderBy(x => x, StringComparer.Ordinal);

            var actual = IdsOf(await AllProductsAsync(session, List + "search=" + Uri.EscapeDataString(term), 60))
                .OrderBy(x => x, StringComparer.Ordinal)
                .ToArray();

            Assert.Contains(id, actual);
            Assert.DoesNotContain(decoy, actual);
            Assert.Equal(expected, actual);
        }

        // The exact AR-2 probe: the single-word term finds the product by Arabic name and the English name does not.
        Assert.False(created["name"]!["en"]!.GetValue<string>().Contains("أحمر"));
        Assert.Contains(id, IdsOf(await GetJsonOkAsync(session, List + "search=" + Uri.EscapeDataString("أحمر"))));
    }

    [Fact]
    public async Task Search_ignores_latin_accents_under_the_accent_insensitive_collation()
    {
        var id = "ar2-accent-" + Guid.NewGuid().ToString("N")[..6];
        await AddProductsAsync(new[] { new ProductSpec { Id = id, NameEn = "Crème Éclat Sérum" } });

        var plain = IdsOf(await GetJsonOkAsync(NewSession(), List + "search=creme%20eclat"));
        var accented = IdsOf(await GetJsonOkAsync(NewSession(), List + "search=" + Uri.EscapeDataString("CRÈME éclat")));

        Assert.Equal(new[] { id }, plain);
        Assert.Equal(new[] { id }, accented);
    }

    [Fact]
    public async Task Arabic_shipping_address_is_stored_and_echoed_identically_in_the_order_snapshot()
    {
        var productId = "ar3-" + Guid.NewGuid().ToString("N")[..8];
        var variantId = productId + "-v";
        await AddProductsAsync(new[]
        {
            new ProductSpec
            {
                Id = productId,
                Price = 700m,
                Variants = new[] { new VariantSpec(variantId, "AR3-" + productId.ToUpperInvariant(), 700m, 10) }
            }
        });

        var address = new
        {
            fullName = "سارة أحمد",
            mobileNumber = "01012345678",
            governorate = "القاهرة",
            city = "القاهرة الجديدة",
            streetAddress = "شارع التسعين الشمالي، فيلا ١٢",
            buildingApt = "الدور الثالث، شقة ٧",
            deliveryNotes = "اتصل قبل الوصول من فضلك"
        };

        var (session, _) = await NewLoggedInSessionAsync();
        var quote = await session.QuoteAsync(new[] { (variantId, 1) });
        var response = await session.SendAsync(
            HttpMethod.Post,
            "/api/v1/orders",
            new
            {
                items = new[] { new { variantId, quantity = 1 } },
                shippingAddress = address,
                customerEmail = "buyer@example.com",
                quoteToken = quote["quoteToken"]!.GetValue<string>()
            },
            NewIdempotencyKey());

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var placed = (await ApiSession.ReadJsonAsync(response))["order"]!;
        var orderId = placed["id"]!.GetValue<string>();

        void AssertEcho(JsonNode order)
        {
            var shipping = order["shippingAddress"]!;
            AssertBytesEqual(address.fullName, shipping["fullName"]!.GetValue<string>());
            AssertBytesEqual(address.governorate, shipping["governorate"]!.GetValue<string>());
            AssertBytesEqual(address.city, shipping["city"]!.GetValue<string>());
            AssertBytesEqual(address.streetAddress, shipping["streetAddress"]!.GetValue<string>());
            AssertBytesEqual(address.buildingApt, shipping["buildingApt"]!.GetValue<string>());
            AssertBytesEqual(address.deliveryNotes, shipping["deliveryNotes"]!.GetValue<string>());
            Assert.Equal(address.mobileNumber, shipping["mobileNumber"]!.GetValue<string>());
        }

        AssertEcho(placed);
        AssertEcho((await GetJsonOkAsync(session, $"/api/v1/orders/{orderId}"))["order"]!);

        var args = new[] { ("@id", (object)orderId) };
        AssertBytesEqual(address.fullName, await ScalarAsync<string>("SELECT AddressFullName FROM Orders WHERE Id = @id", args));
        AssertBytesEqual(address.governorate, await ScalarAsync<string>("SELECT AddressGovernorate FROM Orders WHERE Id = @id", args));
        AssertBytesEqual(address.city, await ScalarAsync<string>("SELECT AddressCity FROM Orders WHERE Id = @id", args));
        AssertBytesEqual(address.streetAddress, await ScalarAsync<string>("SELECT AddressStreetAddress FROM Orders WHERE Id = @id", args));
        AssertBytesEqual(address.buildingApt, await ScalarAsync<string>("SELECT AddressBuildingApt FROM Orders WHERE Id = @id", args));
        AssertBytesEqual(address.deliveryNotes, await ScalarAsync<string>("SELECT AddressDeliveryNotes FROM Orders WHERE Id = @id", args));
    }

    [Fact]
    public async Task Arabic_names_page_without_duplicates_or_gaps_under_every_sort()
    {
        // 30 Arabic-named products created at one instant with one price: every sort key ties, so only the
        // Id tie-break keeps the page boundaries (pageSize 7) consistent.
        var created = new DateTime(2097, 5, 5, 0, 0, 0, DateTimeKind.Utc);
        var letters = new[] { "ا", "أ", "إ", "آ", "ب", "ت", "ث", "ج", "ح", "خ" };
        await AddProductsAsync(Enumerable.Range(0, 30).Select(i => new ProductSpec
        {
            Id = $"ar4-{i:D2}",
            NameAr = $"{letters[i % letters.Length]}{letters[(i / 3) % letters.Length]} منتج {i}",
            NameEn = $"Arabic paging {i}",
            Price = 321m,
            CreatedAtUtc = created
        }));
        var session = NewSession();
        var published = await ScalarAsync<int>("SELECT COUNT(*) FROM Products WHERE Status = 'Published'");

        foreach (var sort in new[] { "featured", "priceAsc", "priceDesc", "newest", "bestSellers" })
        {
            var ids = IdsOf(await AllProductsAsync(session, List + $"sort={sort}", 7));

            Assert.Equal(published, ids.Length);
            Assert.Equal(published, ids.Distinct(StringComparer.Ordinal).Count());
            Assert.All(Enumerable.Range(0, 30), i => Assert.Contains($"ar4-{i:D2}", ids));

            // Within the all-tied run the Id order is ascending and contiguous.
            var run = ids.Where(id => id.StartsWith("ar4-", StringComparison.Ordinal)).ToArray();
            Assert.Equal(run.OrderBy(id => id, StringComparer.Ordinal), run);
        }
    }

    [Fact]
    public async Task Arabic_name_columns_use_the_arabic_ci_ai_collation_and_sort_linguistically()
    {
        Assert.Equal(
            "Arabic_100_CI_AI",
            await ScalarAsync<string>("SELECT CAST(DATABASEPROPERTYEX(DB_NAME(), 'Collation') AS nvarchar(128))"));
        Assert.Equal(
            "Arabic_100_CI_AI",
            await ScalarAsync<string>(
                "SELECT collation_name FROM sys.columns WHERE object_id = OBJECT_ID('Products') AND name = 'NameAr'"));

        // Linguistic order puts every alef form before ba and orders "ا أ" before "أ ب" (binary would not).
        var names = new (string Id, string Ar)[]
        {
            ("ar4s-madda-ba", "آب"),
            ("ar4s-hamza-ba", "أب"),
            ("ar4s-ba", "ب"),
            ("ar4s-alef-hamza", "اأ"),
            ("ar4s-hamza", "أ"),
            ("ar4s-alef", "ا"),
            ("ar4s-tha", "ثمر"),
            ("ar4s-ta", "تمر")
        };
        await AddProductsAsync(names.Select(n => new ProductSpec { Id = n.Id, NameAr = n.Ar }));

        var sqlOrder = await ScalarAsync<string>(
            """
            SELECT STRING_AGG(Id, ',') WITHIN GROUP (ORDER BY NameAr, Id)
            FROM Products WHERE Id LIKE 'ar4s-%'
            """);

        Assert.Equal(
            "ar4s-alef,ar4s-hamza,ar4s-alef-hamza,ar4s-hamza-ba,ar4s-madda-ba,ar4s-ba,ar4s-ta,ar4s-tha",
            sqlOrder);
    }

    [Fact]
    public async Task Idempotency_keys_that_differ_only_by_case_are_distinct()
    {
        var productId = "ar5-" + Guid.NewGuid().ToString("N")[..8];
        var variantId = productId + "-v";
        await AddProductsAsync(new[]
        {
            new ProductSpec
            {
                Id = productId,
                Price = 100m,
                Variants = new[] { new VariantSpec(variantId, "AR5-" + productId.ToUpperInvariant(), 100m, 10) }
            }
        });

        var (session, _) = await NewLoggedInSessionAsync();
        var items = new[] { (variantId, 1) };
        var token = (await session.QuoteAsync(items))["quoteToken"]!.GetValue<string>();
        const string upper = "AbCdEf1234567890";
        const string lower = "abcdef1234567890";

        var first = await session.PlaceOrderAsync(token, upper, items);
        var second = await session.PlaceOrderAsync(token, lower, items);

        // Had the keys collapsed under a case-insensitive comparison the second call would be a 200 replay.
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        var firstBody = await ApiSession.ReadJsonAsync(first);
        var secondBody = await ApiSession.ReadJsonAsync(second);
        Assert.False(firstBody["isDuplicate"]!.GetValue<bool>());
        Assert.False(secondBody["isDuplicate"]!.GetValue<bool>());
        var firstId = firstBody["order"]!["id"]!.GetValue<string>();
        var secondId = secondBody["order"]!["id"]!.GetValue<string>();
        Assert.NotEqual(firstId, secondId);
        Assert.Equal(8, await StockOfAsync(variantId));

        // Each key replays its own order, not the other's.
        var replayUpper = await ApiSession.ReadJsonAsync(await session.PlaceOrderAsync(token, upper, items));
        var replayLower = await ApiSession.ReadJsonAsync(await session.PlaceOrderAsync(token, lower, items));
        Assert.True(replayUpper["isDuplicate"]!.GetValue<bool>());
        Assert.True(replayLower["isDuplicate"]!.GetValue<bool>());
        Assert.Equal(firstId, replayUpper["order"]!["id"]!.GetValue<string>());
        Assert.Equal(secondId, replayLower["order"]!["id"]!.GetValue<string>());
        Assert.Equal(8, await StockOfAsync(variantId));

        Assert.Equal(2, await ScalarAsync<int>(
            "SELECT COUNT(*) FROM CheckoutIdempotency WHERE [Key] IN (@a, @b)", ("@a", upper), ("@b", lower)));
    }

    [Fact]
    public async Task Machine_key_columns_are_binary_so_case_variants_stay_distinct()
    {
        Assert.Equal(
            "Latin1_General_100_BIN2",
            await ScalarAsync<string>(
                "SELECT collation_name FROM sys.columns WHERE object_id = OBJECT_ID('CheckoutIdempotency') AND name = 'Key'"));
        Assert.Equal(
            "Latin1_General_100_BIN2",
            await ScalarAsync<string>(
                "SELECT collation_name FROM sys.columns WHERE object_id = OBJECT_ID('ProductVariants') AND name = 'Sku'"));

        // The database itself keeps 'LUM-LIP-02' and 'lum-lip-02' apart (rolled back, nothing persists).
        var distinct = await ScalarAsync<int>(
            """
            SET NOCOUNT ON;
            BEGIN TRAN;
            INSERT INTO ProductVariants (Id, ProductId, Sku, Price, Stock, IsActive, CreatedAtUtc, UpdatedAtUtc)
            VALUES (N'ar5-case-probe', N'prod-1', N'lum-lip-02', 1, 0, 0, SYSUTCDATETIME(), SYSUTCDATETIME());
            SELECT COUNT(DISTINCT Sku) FROM ProductVariants WHERE Sku IN (N'LUM-LIP-02', N'lum-lip-02');
            ROLLBACK;
            """);

        Assert.Equal(2, distinct);
        Assert.Equal(0, await ScalarAsync<int>("SELECT COUNT(*) FROM ProductVariants WHERE Id = N'ar5-case-probe'"));
    }

    [Fact]
    public async Task Sku_is_normalised_to_uppercase_on_create_and_a_case_variant_is_rejected_as_a_duplicate()
    {
        var token = Guid.NewGuid().ToString("N")[..8];
        var lowerSku = "lum-lip-" + token;
        var upperSku = lowerSku.ToUpperInvariant();
        var (admin, created) = await CreateProductViaAdminAsync(
            null, "SKU probe " + token, "اختبار", new[] { VariantPayload("  " + lowerSku + " ") });
        var id = created["id"]!.GetValue<string>();

        // Stored and returned trimmed and upper-cased, through the API and in SQL.
        Assert.Equal(upperSku, created["variants"]![0]!["sku"]!.GetValue<string>());
        Assert.Equal(upperSku, (await GetJsonOkAsync(NewSession(), $"/api/v1/products/{id}"))["product"]!["variants"]![0]!["sku"]!.GetValue<string>());
        Assert.Equal(upperSku, await ScalarAsync<string>("SELECT TOP 1 Sku FROM ProductVariants WHERE ProductId = @id", ("@id", id)));

        var productsBefore = await ScalarAsync<int>("SELECT COUNT(*) FROM Products");
        foreach (var duplicate in new[] { upperSku, lowerSku, "Lum-Lip-" + token })
        {
            await admin.RefreshCsrfAsync();
            var response = await admin.SendAsync(
                HttpMethod.Post,
                "/api/v1/admin/products",
                await AdminProductPayloadAsync("SKU duplicate " + token, "اختبار", new[] { VariantPayload(duplicate) }));

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var body = await ApiSession.ReadJsonAsync(response);
            Assert.Equal("SkuAlreadyExists", body["errorCode"]!.GetValue<string>());
            Assert.Contains(upperSku, body["detail"]!.GetValue<string>());
        }

        Assert.Equal(productsBefore, await ScalarAsync<int>("SELECT COUNT(*) FROM Products"));
        Assert.Equal(1, await ScalarAsync<int>("SELECT COUNT(*) FROM ProductVariants WHERE Sku = @sku", ("@sku", upperSku)));
    }

    [Fact]
    public async Task Creating_a_variant_with_a_seeded_sku_in_lower_case_is_rejected()
    {
        // 'LUM-LIP-02' belongs to the seeded variant var-1-2; the AR-6 spelling must hit it.
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);
        await admin.RefreshCsrfAsync();

        var response = await admin.SendAsync(
            HttpMethod.Post,
            "/api/v1/admin/products",
            await AdminProductPayloadAsync("Seeded SKU clash", "اختبار", new[] { VariantPayload("lum-lip-02") }));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("SkuAlreadyExists", (await ApiSession.ReadJsonAsync(response))["errorCode"]!.GetValue<string>());
        Assert.Equal(1, await ScalarAsync<int>("SELECT COUNT(*) FROM ProductVariants WHERE Sku = N'LUM-LIP-02'"));
    }

    [Fact]
    public async Task Two_case_variants_of_one_sku_inside_a_single_product_are_rejected()
    {
        var token = Guid.NewGuid().ToString("N")[..8];
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);
        await admin.RefreshCsrfAsync();

        var response = await admin.SendAsync(
            HttpMethod.Post,
            "/api/v1/admin/products",
            await AdminProductPayloadAsync(
                "Twin SKUs " + token,
                "اختبار",
                new[] { VariantPayload("twin-" + token), VariantPayload("TWIN-" + token) }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await ApiSession.ReadJsonAsync(response);
        Assert.Equal("ValidationFailed", body["errorCode"]!.GetValue<string>());
        Assert.Equal("Duplicate SKU in this product", body["errors"]!["variants[1].sku"]![0]!.GetValue<string>());
    }

    [Fact]
    public async Task Updating_a_variant_to_another_products_sku_in_different_case_is_rejected()
    {
        var token = Guid.NewGuid().ToString("N")[..8];
        var (admin, owner) = await CreateProductViaAdminAsync(
            null, "SKU owner " + token, "اختبار", new[] { VariantPayload("OWN-" + token) });
        var (_, other) = await CreateProductViaAdminAsync(
            admin, "SKU other " + token, "اختبار", new[] { VariantPayload("OTH-" + token) });
        var otherId = other["id"]!.GetValue<string>();
        var otherVariantId = other["variants"]![0]!["id"]!.GetValue<string>();

        await admin.RefreshCsrfAsync();
        var response = await admin.SendAsync(
            HttpMethod.Put,
            $"/api/v1/admin/products/{otherId}",
            await AdminProductPayloadAsync(
                "SKU other " + token,
                "اختبار",
                new[] { VariantPayload("own-" + token.ToLowerInvariant(), id: otherVariantId) }));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("SkuAlreadyExists", (await ApiSession.ReadJsonAsync(response))["errorCode"]!.GetValue<string>());
        Assert.Equal(
            "OTH-" + token.ToUpperInvariant(),
            await ScalarAsync<string>("SELECT Sku FROM ProductVariants WHERE Id = @id", ("@id", otherVariantId)));
        Assert.Equal(owner["id"]!.GetValue<string>(), await ScalarAsync<string>(
            "SELECT ProductId FROM ProductVariants WHERE Sku = @sku", ("@sku", "OWN-" + token.ToUpperInvariant())));
    }
}
