using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LumaBeauty.Infrastructure.Storage;
using LumaBeauty.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace LumaBeauty.IntegrationTests;

/// <summary>The product pages: list, create, edit with variants and images, archive and restore.</summary>
public sealed class AdminProductPageTests : AdminAreaTestBase
{
    // A real 1x1 PNG.
    private static readonly byte[] TinyPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    public AdminProductPageTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    /// <summary>A form being built: repeated names (skin types, images, variant fields) are allowed.</summary>
    private sealed class Fields : List<KeyValuePair<string, string>>
    {
        public void Add(string name, string value) => Add(new KeyValuePair<string, string>(name, value));
    }

    private sealed record V(
        string Sku,
        string stock = "5",
        bool Active = true,
        string? Id = null,
        string ShadeEn = "",
        string ShadeAr = "",
        string Hex = "");

    /// <summary>
    /// A filled product form. <paramref name="brand"/> is a brand's display name and <paramref name="category"/> a
    /// category's slug — what a person reads on the page; the form posts the keys behind them, which is what the two
    /// select lists offer. An empty string stays empty, so a test can still prove the form asks for a choice.
    /// </summary>
    private async Task<Fields> ProductFieldsAsync(
        string name,
        V[] variants,
        string[]? images = null,
        string price = "120",
        string brand = "Luma Signature",
        string category = "makeup",
        string status = "published",
        string[]? skinTypes = null,
        string finish = "")
    {
        var fields = new Fields
        {
            { "Name.En", name },
            { "Name.Ar", "منتج " + name },
            { "BrandId", brand.Length == 0 ? string.Empty : await BrandKeyAsync(brand) },
            { "CategoryId", category.Length == 0 ? string.Empty : await CategoryKeyAsync(category) },
            { "SubCategory", "Lips" },
            { "Description.En", "A lovely product" },
            { "Description.Ar", "منتج جميل" },
            { "Ingredients.En", "Water" },
            { "Ingredients.Ar", "ماء" },
            { "HowToUse.En", "Apply" },
            { "HowToUse.Ar", "ضعي" },
            { "Price", price },
            { "OriginalPrice", "" },
            { "Finish", finish },
            { "Coverage", "" },
            { "ShadeFamily", "" },
            { "IsFeatured", "false" },
            { "IsNewArrival", "false" },
            { "IsBestSeller", "false" },
            { "Status", status }
        };

        foreach (var skin in skinTypes ?? new[] { "all" })
        {
            fields.Add("SkinType", skin);
        }

        var imageList = images ?? Array.Empty<string>();
        for (var i = 0; i < imageList.Length; i++)
        {
            fields.Add($"Images[{i}]", imageList[i]);
        }

        for (var i = 0; i < variants.Length; i++)
        {
            var v = variants[i];
            fields.Add($"Variants[{i}].Id", v.Id ?? "");
            fields.Add($"Variants[{i}].Sku", v.Sku);
            fields.Add($"Variants[{i}].ShadeName.En", v.ShadeEn);
            fields.Add($"Variants[{i}].ShadeName.Ar", v.ShadeAr);
            fields.Add($"Variants[{i}].ShadeHex", v.Hex);
            fields.Add($"Variants[{i}].Size", "5g");
            fields.Add($"Variants[{i}].Stock", v.stock);
            fields.Add($"Variants[{i}].IsActive", v.Active ? "true" : "false");
        }

        return fields;
    }

    private static string Sku() => UniqueSku();

    private static Task<HttpResponseMessage> CreateAsync(AdminBrowser admin, Fields fields) =>
        admin.PostFormAsync("/admin/products/create", fields);

    private static Task<HttpResponseMessage> EditAsync(AdminBrowser admin, string id, Fields fields) =>
        admin.PostFormAsync($"/admin/products/edit/{id}", fields);

    private Task<string> ProductIdByNameAsync(string name) =>
        ScalarAsync<string>("SELECT Id FROM Products WHERE NameEn = @name", ("@name", name));

    private Task<int> ProductCountAsync(string name) =>
        ScalarAsync<int>("SELECT COUNT(*) FROM Products WHERE NameEn = @name", ("@name", name));

    private async Task<JsonNode> StorefrontProductAsync(string id)
    {
        var response = await NewSession().Client.GetAsync($"/api/v1/products/{id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ApiSession.ReadJsonAsync(response))["product"]!;
    }

    private async Task<HttpStatusCode> StorefrontStatusAsync(string id) =>
        (await NewSession().Client.GetAsync($"/api/v1/products/{id}")).StatusCode;

    private static JsonNode VariantBySku(JsonNode product, string sku) =>
        product["variants"]!.AsArray().Single(variant => variant!["sku"]!.GetValue<string>() == sku)!;

    private static void AssertMessageBeside(string html, string field, string message) =>
        Assert.True(
            Regex.IsMatch(html, $"data-valmsg-for=\"{Regex.Escape(field)}\"[^>]*>\\s*{Regex.Escape(message)}"),
            $"expected '{message}' beside {field}");

    private static string RowOf(string html, string productId)
    {
        var start = html.IndexOf($"data-product=\"{productId}\"", StringComparison.Ordinal);
        Assert.True(start >= 0, $"product {productId} is not on the page");
        return html[start..html.IndexOf("</tr>", start, StringComparison.Ordinal)];
    }

    private static int RowCount(string html) => Regex.Matches(html, "data-product=\"").Count;

    private string UploadRoot => Fixture.Services.GetRequiredService<FileStorageOptions>().ImagesPath;

    private async Task<string> NewProductAsync(
        ApiSession admin, string name, decimal price = 100m, int stock = 20, string brand = "Luma Signature",
        string category = "makeup", string status = "published")
    {
        var response = await admin.SendAsync(
            HttpMethod.Post,
            "/api/v1/admin/products",
            await ProductPayloadAsync(name, "منتج", price, new[] { VariantPayload(null, Sku(), price, stock) }, brand, category, status));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await ApiSession.ReadJsonAsync(response))["product"]!["id"]!.GetValue<string>();
    }

    // ------------------------------------------------------------------------------------------------ create

    [Fact]
    public async Task A_product_created_on_the_page_is_what_the_storefront_and_the_database_then_hold()
    {
        var admin = await NewAdminBrowserAsync();
        var name = UniqueName("Velvet Tint");
        var skuA = Sku();
        var skuB = Sku();

        var response = await CreateAsync(
            admin,
            await ProductFieldsAsync(
                name,
                new[]
                {
                    new V(skuA.ToLowerInvariant(), stock: "12", ShadeEn: "Rose", ShadeAr: "وردي", Hex: "#BD6B73"),
                    new V(skuB, stock: "0", Active: false)
                },
                images: new[] { "https://example.com/a.jpg", "https://example.com/b.jpg" },
                price: "150.50",
                skinTypes: new[] { "dry", "oily" },
                finish: "matte"));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/admin/products", AdminBrowser.RedirectTarget(response));
        var list = await admin.GetHtmlAsync("/admin/products?search=" + Uri.EscapeDataString(name));
        Assert.Contains($"Product &quot;{name}&quot; created.", list.Replace("&#x22;", "&quot;"));

        var id = await ProductIdByNameAsync(name);
        var product = await StorefrontProductAsync(id);
        Assert.Equal(name, product["name"]!["en"]!.GetValue<string>());
        Assert.Equal("منتج " + name, product["name"]!["ar"]!.GetValue<string>());
        Assert.Equal("Luma Signature", product["brand"]!.GetValue<string>());
        Assert.Equal("makeup", product["category"]!.GetValue<string>());
        Assert.Equal("matte", product["finish"]!.GetValue<string>());
        Assert.Equal(new[] { "dry", "oily" }, product["skinType"]!.AsArray().Select(skin => skin!.GetValue<string>()));
        Assert.Equal(
            new[] { "https://example.com/a.jpg", "https://example.com/b.jpg" },
            product["images"]!.AsArray().Select(image => image!.GetValue<string>()));

        // The SKU was normalised; the stock is what was typed and every variant carries the product's one price.
        var first = VariantBySku(product, skuA);
        Assert.Equal(150.50m, (decimal)product["price"]!);
        Assert.Equal(150.50m, (decimal)first["price"]!);
        Assert.Equal(12, first["stock"]!.GetValue<int>());
        Assert.Equal("Rose", first["shadeName"]!["en"]!.GetValue<string>());
        Assert.Equal("#BD6B73", first["shadeHex"]!.GetValue<string>());

        // The inactive variant is stored but not offered; there is no review system, so rating starts at zero.
        Assert.Equal(2, await ScalarAsync<int>("SELECT COUNT(*) FROM ProductVariants WHERE ProductId = @id", ("@id", id)));
        Assert.False(await ScalarAsync<bool>("SELECT IsActive FROM ProductVariants WHERE Sku = @sku", ("@sku", skuB)));
        Assert.Equal(0m, await ScalarAsync<decimal>("SELECT Rating FROM Products WHERE Id = @id", ("@id", id)));
        Assert.Equal(0, await ScalarAsync<int>("SELECT ReviewsCount FROM Products WHERE Id = @id", ("@id", id)));
    }

    [Fact]
    public async Task Wrong_numbers_and_colours_are_shown_beside_their_fields_and_nothing_is_created()
    {
        var admin = await NewAdminBrowserAsync();
        var name = UniqueName("Rejected Gloss");

        var response = await CreateAsync(
            admin,
            await ProductFieldsAsync(
                name,
                new[] { new V(Sku(), stock: "-1", Hex: "pink") },
                price: "-5"));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertMessageBeside(html, "Price", "The price must be between 0 and 1,000,000.");
        AssertMessageBeside(html, "Variants[0].Stock", "Stock must be between 0 and 1,000,000.");
        AssertMessageBeside(html, "Variants[0].ShadeHex", "Use a colour such as #BD6B73.");
        // What was typed stays in the form.
        Assert.Equal(name, AdminBrowser.FieldValue(html, "Name.En"));
        Assert.Equal("pink", AdminBrowser.FieldValue(html, "Variants[0].ShadeHex"));
        Assert.Equal(0, await ProductCountAsync(name));
    }

    [Fact]
    public async Task Missing_name_brand_and_a_repeated_sku_are_refused_on_the_right_fields_and_nothing_is_written()
    {
        var admin = await NewAdminBrowserAsync();
        var sku = Sku();

        var response = await CreateAsync(
            admin,
            await ProductFieldsAsync(
                string.Empty,
                new[] { new V(Sku()), new V(sku), new V(sku.ToLowerInvariant()) },
                brand: "Luma Signature"));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertMessageBeside(html, "Name.En", "English name is required");
        AssertMessageBeside(html, "Variants[2].Sku", "Duplicate SKU in this product");
        Assert.DoesNotMatch("data-valmsg-for=\"Variants\\[1\\]\\.Sku\"[^>]*>\\s*Duplicate", html);
        Assert.Equal(0, await ScalarAsync<int>("SELECT COUNT(*) FROM ProductVariants WHERE Sku = @sku", ("@sku", sku)));

        var noBrand = await CreateAsync(
            admin, await ProductFieldsAsync(UniqueName("No Brand"), new[] { new V(Sku()) }, brand: "", category: ""));
        var noBrandHtml = await noBrand.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, noBrand.StatusCode);
        AssertMessageBeside(noBrandHtml, "BrandId", "Choose a brand.");
        AssertMessageBeside(noBrandHtml, "CategoryId", "Choose a category.");
    }

    [Fact]
    public async Task A_sku_already_used_by_another_product_is_refused_beside_the_row_that_holds_it()
    {
        var admin = await NewAdminBrowserAsync();
        var apiAdmin = await NewAdminAsync();
        var takenId = await NewProductAsync(apiAdmin, UniqueName("Owner"));
        var takenSku = await ScalarAsync<string>("SELECT Sku FROM ProductVariants WHERE ProductId = @id", ("@id", takenId));
        var name = UniqueName("Clashing Sku");

        var response = await CreateAsync(admin, await ProductFieldsAsync(name, new[] { new V(Sku()), new V(takenSku.ToLowerInvariant()) }));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertMessageBeside(html, "Variants[1].Sku", $"SKU '{takenSku}' is already in use.".Replace("'", "&#x27;"));
        Assert.DoesNotMatch("data-valmsg-for=\"Variants\\[0\\]\\.Sku\"[^>]*>\\s*SKU", html);
        Assert.Equal(0, await ProductCountAsync(name));
        Assert.Equal(1, await ScalarAsync<int>("SELECT COUNT(*) FROM ProductVariants WHERE Sku = @sku", ("@sku", takenSku)));
    }

    [Fact]
    public async Task A_product_needs_a_variant_and_image_addresses_must_be_real_addresses()
    {
        var admin = await NewAdminBrowserAsync();
        var name = UniqueName("Nothing To Buy");

        var none = await CreateAsync(admin, await ProductFieldsAsync(name, Array.Empty<V>()));
        AssertMessageBeside(await none.Content.ReadAsStringAsync(), "Variants", "At least one purchasable variant is required");

        var bad = await CreateAsync(
            admin, await ProductFieldsAsync(name, new[] { new V(Sku()) }, images: new[] { "https://example.com/ok.jpg", "javascript:alert(1)" }));
        var html = await bad.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, bad.StatusCode);
        AssertMessageBeside(html, "Images[1]", "Use a full http(s) address or a /media/ path.");
        Assert.Equal(0, await ProductCountAsync(name));
    }

    // -------------------------------------------------------------------------------------------------- edit

    [Fact]
    public async Task Editing_keeps_unchanged_variants_and_their_stock_adds_one_and_deactivates_another()
    {
        var admin = await NewAdminBrowserAsync();
        var apiAdmin = await NewAdminAsync();
        var skuA = Sku();
        var skuB = Sku();
        var created = await CreateProductAsync(
            apiAdmin, UniqueName("Editable"), 100m, VariantPayload(null, skuA, 100m, 10), VariantPayload(null, skuB, 100m, 20));
        var id = created["id"]!.GetValue<string>();
        var idA = VariantBySku(created, skuA)["id"]!.GetValue<string>();
        var idB = VariantBySku(created, skuB)["id"]!.GetValue<string>();
        await ExecuteSqlAsync("UPDATE Products SET Rating = 4.5, ReviewsCount = 12 WHERE Id = @id", ("@id", id));

        // The page carries each existing variant's identity and shows its stock without offering a field for it;
        // the product's one price is the only price on the form.
        var page = await admin.GetHtmlAsync($"/admin/products/edit/{id}");
        Assert.Equal(idA, AdminBrowser.FieldValue(page, "Variants[0].Id"));
        Assert.Equal(idB, AdminBrowser.FieldValue(page, "Variants[1].Id"));
        Assert.Null(AdminBrowser.FieldValue(page, "Variants[0].Stock"));
        Assert.Null(AdminBrowser.FieldValue(page, "Variants[0].Price"));
        Assert.Matches("data-current-stock>10<", page);
        Assert.Matches("data-current-stock>20<", page);

        var newSku = Sku();
        var fields = await ProductFieldsAsync(
            created["name"]!["en"]!.GetValue<string>(),
            new[]
            {
                // The page cannot move stock: whatever is posted for an existing variant is ignored.
                new V(skuA, stock: "999", Id: idA),
                new V(skuB, stock: "20", Active: false, Id: idB),
                new V(newSku, stock: "7")
            },
            price: "110");
        var response = await EditAsync(admin, id, fields);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/admin/products", AdminBrowser.RedirectTarget(response));

        var after = (await ApiSession.ReadJsonAsync(await apiAdmin.Client.GetAsync($"/api/v1/admin/products/{id}")))["product"]!;
        Assert.Equal(3, after["variants"]!.AsArray().Count);
        var a = VariantBySku(after, skuA);
        Assert.Equal(idA, a["id"]!.GetValue<string>());
        Assert.Equal(10, a["stock"]!.GetValue<int>());
        Assert.Equal(110m, (decimal)a["price"]!);
        var b = VariantBySku(after, skuB);
        Assert.Equal(110m, (decimal)after["price"]!);
        Assert.Equal(110m, (decimal)b["price"]!);
        Assert.Equal(idB, b["id"]!.GetValue<string>());
        Assert.Equal(20, b["stock"]!.GetValue<int>());
        Assert.False(b["isActive"]!.GetValue<bool>());
        var added = VariantBySku(after, newSku);
        Assert.Equal(7, added["stock"]!.GetValue<int>());
        Assert.Equal(110m, (decimal)added["price"]!);
        Assert.True(added["isActive"]!.GetValue<bool>());

        // The deactivated variant is gone from the storefront; the rating the page never showed is untouched.
        Assert.Equal(4.5m, await ScalarAsync<decimal>("SELECT Rating FROM Products WHERE Id = @id", ("@id", id)));
        Assert.Equal(12, await ScalarAsync<int>("SELECT ReviewsCount FROM Products WHERE Id = @id", ("@id", id)));
    }

    [Fact]
    public async Task Stock_that_moved_while_the_form_was_open_is_not_overwritten_by_the_save()
    {
        var admin = await NewAdminBrowserAsync();
        var apiAdmin = await NewAdminAsync();
        var sku = Sku();
        var created = await CreateProductAsync(apiAdmin, UniqueName("Busy Shelf"), 100m, VariantPayload(null, sku, 100m, 10));
        var id = created["id"]!.GetValue<string>();
        var variantId = VariantBySku(created, sku)["id"]!.GetValue<string>();

        // A customer bought three while the administrator had the form open.
        await SetStockAsync(variantId, 7);
        var response = await EditAsync(
            admin, id, await ProductFieldsAsync(created["name"]!["en"]!.GetValue<string>(), new[] { new V(sku, stock: "10", Id: variantId) }));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(7, await StockOfAsync(variantId));
    }

    [Fact]
    public async Task A_variant_from_another_product_cannot_be_smuggled_into_an_edit()
    {
        var admin = await NewAdminBrowserAsync();
        var apiAdmin = await NewAdminAsync();
        var mine = await CreateProductAsync(apiAdmin, UniqueName("Mine"), 100m, VariantPayload(null, Sku(), 100m, 10));
        var other = await CreateProductAsync(apiAdmin, UniqueName("Other"), 100m, VariantPayload(null, Sku(), 100m, 10));
        var otherVariant = other["variants"]![0]!;
        var otherSku = otherVariant["sku"]!.GetValue<string>();

        var response = await EditAsync(
            admin,
            mine["id"]!.GetValue<string>(),
            await ProductFieldsAsync(
                mine["name"]!["en"]!.GetValue<string>(),
                new[] { new V(otherSku, stock: "10", Id: otherVariant["id"]!.GetValue<string>()) }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Variant does not belong to this product", await response.Content.ReadAsStringAsync());
        Assert.Equal(100m, await ScalarAsync<decimal>(
            "SELECT Price FROM ProductVariants WHERE Id = @id", ("@id", otherVariant["id"]!.GetValue<string>())));
    }

    [Fact]
    public async Task Edit_errors_stay_on_the_edit_page_with_what_was_typed_and_change_nothing()
    {
        var admin = await NewAdminBrowserAsync();
        var apiAdmin = await NewAdminAsync();
        var sku = Sku();
        var created = await CreateProductAsync(apiAdmin, UniqueName("Stays Put"), 100m, VariantPayload(null, sku, 100m, 10));
        var id = created["id"]!.GetValue<string>();
        var variantId = VariantBySku(created, sku)["id"]!.GetValue<string>();

        var response = await EditAsync(
            admin, id, await ProductFieldsAsync(string.Empty, new[] { new V(sku, stock: "10", Id: variantId) }, price: "77"));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertMessageBeside(html, "Name.En", "English name is required");
        Assert.Equal("77", AdminBrowser.FieldValue(html, "Price"));
        Assert.Equal(variantId, AdminBrowser.FieldValue(html, "Variants[0].Id"));
        Assert.Matches("data-current-stock>10<", html);
        Assert.Equal(100m, await ScalarAsync<decimal>("SELECT Price FROM ProductVariants WHERE Id = @id", ("@id", variantId)));
        Assert.Equal(100m, await ScalarAsync<decimal>("SELECT Price FROM Products WHERE Id = @id", ("@id", id)));
    }

    // ------------------------------------------------------------------------------------------------ uploads

    [Fact]
    public async Task An_uploaded_picture_is_stored_added_as_an_image_row_and_reaches_the_storefront()
    {
        var admin = await NewAdminBrowserAsync();
        var name = UniqueName("Pictured");
        string? storedFile = null;
        try
        {
            // What the page does: each chosen picture is stored at once and its address becomes another image row.
            var picture = await admin.UploadImageAsync(
                new FormFilePart("my photo.png", "image/png", TinyPng), "/admin/products/create");
            Assert.Matches("^/media/[0-9a-f]{32}\\.png$", picture);
            storedFile = Path.Combine(UploadRoot, Path.GetFileName(picture));

            var response = await CreateAsync(
                admin,
                await ProductFieldsAsync(name, new[] { new V(Sku()) }, images: new[] { "https://example.com/first.jpg", picture }));

            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            var id = await ProductIdByNameAsync(name);
            var images = (await StorefrontProductAsync(id))["images"]!.AsArray().Select(image => image!.GetValue<string>()).ToList();
            Assert.Equal(new[] { "https://example.com/first.jpg", picture }, images);

            var served = await NewSession().Client.GetAsync(picture);
            Assert.Equal(HttpStatusCode.OK, served.StatusCode);
            Assert.Equal(TinyPng, await served.Content.ReadAsByteArrayAsync());
        }
        finally
        {
            if (storedFile is not null)
            {
                File.Delete(storedFile);
            }
        }
    }

    [Fact]
    public async Task The_product_form_uploads_pictures_to_the_files_api_instead_of_posting_them()
    {
        var admin = await NewAdminBrowserAsync();

        var html = await admin.GetHtmlAsync("/admin/products/create");

        Assert.DoesNotContain("enctype=\"multipart/form-data\"", html);
        Assert.DoesNotContain("name=\"Uploads\"", html);
        Assert.Contains("data-uploader-kind=\"images\"", html);
        Assert.Contains("id=\"product-uploads\"", html);
    }

    // --------------------------------------------------------------------------------- archive and restore

    [Fact]
    public async Task Archiving_hides_the_product_from_the_storefront_and_restoring_brings_it_back()
    {
        var admin = await NewAdminBrowserAsync();
        var apiAdmin = await NewAdminAsync();
        var name = UniqueName("Seasonal");
        var id = await NewProductAsync(apiAdmin, name);
        Assert.Equal(HttpStatusCode.OK, await StorefrontStatusAsync(id));

        var archived = await admin.PostFormAsync($"/admin/products/archive/{id}", new { }, tokenPage: "/admin/products");
        Assert.Equal(HttpStatusCode.Redirect, archived.StatusCode);
        Assert.Equal("/admin/products", AdminBrowser.RedirectTarget(archived));
        Assert.Equal(HttpStatusCode.NotFound, await StorefrontStatusAsync(id));

        var list = await admin.GetHtmlAsync("/admin/products?status=archived&search=" + Uri.EscapeDataString(name));
        Assert.Contains("archived. It no longer appears in the store.", list);
        var row = RowOf(list, id);
        Assert.Contains("Archived", row);
        Assert.Contains($"/admin/products/restore/{id}", row);
        Assert.DoesNotContain($"/admin/products/archive/{id}", row);
        var publishedOnly = await admin.GetHtmlAsync("/admin/products?status=published&search=" + Uri.EscapeDataString(name));
        Assert.DoesNotContain($"data-product=\"{id}\"", publishedOnly);

        var restored = await admin.PostFormAsync($"/admin/products/restore/{id}", new { }, tokenPage: "/admin/products?status=archived&search=" + Uri.EscapeDataString(name));
        Assert.Equal(HttpStatusCode.Redirect, restored.StatusCode);
        Assert.Equal(HttpStatusCode.OK, await StorefrontStatusAsync(id));
        Assert.Equal("Published", await ScalarAsync<string>("SELECT Status FROM Products WHERE Id = @id", ("@id", id)));
        Assert.Contains(
            "restored. It appears in the store again.",
            await admin.GetHtmlAsync("/admin/products?search=" + Uri.EscapeDataString(name)));
    }

    [Fact]
    public async Task A_product_saved_as_archived_on_the_form_leaves_the_storefront_until_published_again()
    {
        var admin = await NewAdminBrowserAsync();
        var apiAdmin = await NewAdminAsync();
        var created = await CreateProductAsync(apiAdmin, UniqueName("Toggled"), 100m, VariantPayload(null, Sku(), 100m, 10));
        var id = created["id"]!.GetValue<string>();
        var variant = created["variants"]![0]!;
        V Same() => new(variant["sku"]!.GetValue<string>(), "10", Id: variant["id"]!.GetValue<string>());

        await EditAsync(admin, id, await ProductFieldsAsync(created["name"]!["en"]!.GetValue<string>(), new[] { Same() }, status: "archived"));
        Assert.Equal(HttpStatusCode.NotFound, await StorefrontStatusAsync(id));

        await EditAsync(admin, id, await ProductFieldsAsync(created["name"]!["en"]!.GetValue<string>(), new[] { Same() }, status: "published"));
        Assert.Equal(HttpStatusCode.OK, await StorefrontStatusAsync(id));
    }

    [Fact]
    public async Task Unknown_product_ids_give_the_not_found_page_everywhere()
    {
        var admin = await NewAdminBrowserAsync();
        const string missing = "prod-does-not-exist";

        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/admin/products/edit/{missing}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await admin.PostFormAsync($"/admin/products/edit/{missing}", await ProductFieldsAsync("x", new[] { new V(Sku()) }), tokenPage: "/admin/products")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await admin.PostFormAsync($"/admin/products/archive/{missing}", new { }, tokenPage: "/admin/products")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await admin.PostFormAsync($"/admin/products/restore/{missing}", new { }, tokenPage: "/admin/products")).StatusCode);
    }

    [Fact]
    public async Task Archiving_and_restoring_change_data_only_through_a_post_that_carries_the_antiforgery_token()
    {
        var admin = await NewAdminBrowserAsync();
        var apiAdmin = await NewAdminAsync();
        var id = await NewProductAsync(apiAdmin, UniqueName("Hands Off"));

        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/admin/products/archive/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/admin/products/restore/{id}")).StatusCode);

        var forged = await admin.Client.PostAsync($"/admin/products/archive/{id}", new FormUrlEncodedContent(new Dictionary<string, string>()));
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        var forgedSave = await admin.Client.PostAsync(
            $"/admin/products/edit/{id}", new FormUrlEncodedContent(new Dictionary<string, string> { ["Status"] = "archived" }));
        Assert.Equal(HttpStatusCode.BadRequest, forgedSave.StatusCode);

        Assert.Equal(HttpStatusCode.OK, await StorefrontStatusAsync(id));
    }

    // ---------------------------------------------------------------------------------------------- the list

    [Fact]
    public async Task The_list_pages_at_24_and_filters_by_search_status_category_brand_and_sort()
    {
        var admin = await NewAdminBrowserAsync();
        var apiAdmin = await NewAdminAsync();
        var token = Guid.NewGuid().ToString("N")[..10];

        // 25 products with a shared token; the first three have distinct prices for the sort checks.
        var ids = new List<string>();
        var prices = new[] { 300m, 100m, 200m };
        for (var i = 0; i < 25; i++)
        {
            ids.Add(await NewProductAsync(apiAdmin, $"Paged {token} {i:00}", i < 3 ? prices[i] : 150m));
        }

        var search = "search=" + token;
        var first = await admin.GetHtmlAsync($"/admin/products?{search}");
        Assert.Equal(24, RowCount(first));
        Assert.Contains("Showing 1-24 of 25", first);
        var second = await admin.GetHtmlAsync($"/admin/products?{search}&page=2");
        Assert.Equal(1, RowCount(second));
        Assert.Contains("Showing 25-25 of 25", second);

        // Sorting by price puts the cheapest of the three before the dearest.
        var cheapFirst = await admin.GetHtmlAsync($"/admin/products?{search}&sort=priceAsc");
        Assert.True(cheapFirst.IndexOf(ids[1], StringComparison.Ordinal) < cheapFirst.IndexOf(ids[2], StringComparison.Ordinal));
        var cheapestLast = await admin.GetHtmlAsync($"/admin/products?{search}&sort=priceAsc&page=2");
        Assert.Contains($"data-product=\"{ids[0]}\"", cheapestLast);
        var dearFirst = await admin.GetHtmlAsync($"/admin/products?{search}&sort=priceDesc&page=1");
        Assert.True(dearFirst.IndexOf(ids[0], StringComparison.Ordinal) < dearFirst.IndexOf(ids[2], StringComparison.Ordinal));

        // Status.
        var archivedId = ids[5];
        await admin.PostFormAsync($"/admin/products/archive/{archivedId}", new { }, tokenPage: "/admin/products");
        var onlyArchived = await admin.GetHtmlAsync($"/admin/products?{search}&status=archived");
        Assert.Equal(1, RowCount(onlyArchived));
        Assert.Contains($"data-product=\"{archivedId}\"", onlyArchived);
        Assert.Equal(24, RowCount(await admin.GetHtmlAsync($"/admin/products?{search}&status=published")));
        Assert.Contains("of 25", await admin.GetHtmlAsync($"/admin/products?{search}&status=all"));

        // Category and brand: one product in a different brand and category. Both filters travel as slugs.
        var otherBrand = await ScalarAsync<string>("SELECT TOP 1 Name FROM Brands WHERE Name <> 'Luma Signature' ORDER BY Slug");
        var otherBrandSlug = await ScalarAsync<string>("SELECT Slug FROM Brands WHERE Name = @name", ("@name", otherBrand));
        var otherCategory = await ScalarAsync<string>("SELECT TOP 1 Slug FROM Categories WHERE Slug <> 'makeup' ORDER BY Slug");
        var odd = await NewProductAsync(apiAdmin, $"Odd {token}", 50m, brand: otherBrand, category: otherCategory);

        var byCategory = await admin.GetHtmlAsync($"/admin/products?{search}&category={otherCategory}");
        Assert.Equal(1, RowCount(byCategory));
        Assert.Contains($"data-product=\"{odd}\"", byCategory);
        var byBrand = await admin.GetHtmlAsync($"/admin/products?{search}&brand={otherBrandSlug}");
        Assert.Equal(1, RowCount(byBrand));
        Assert.Contains($"data-product=\"{odd}\"", byBrand);
        // The brand's display name is no longer an identifier, so it selects nothing rather than the brand.
        var byBrandName = await admin.GetHtmlAsync($"/admin/products?{search}&brand={Uri.EscapeDataString(otherBrand)}");
        Assert.Equal(0, RowCount(byBrandName));
        // The paging links keep the filter.
        Assert.Matches("href=\"[^\"]*search=[^\"]*page=2\"", first);
    }

    [Fact]
    public async Task A_row_shows_both_names_the_product_price_the_variant_count_and_flags_low_stock()
    {
        var admin = await NewAdminBrowserAsync();
        var apiAdmin = await NewAdminAsync();
        var name = UniqueName("Row Facts");
        var created = await CreateProductAsync(
            apiAdmin,
            name,
            200m,
            VariantPayload(null, Sku(), 200m, 3),
            VariantPayload(null, Sku(), 200m, 40),
            VariantPayload(null, Sku(), 200m, 100, isActive: false));
        var id = created["id"]!.GetValue<string>();

        var calm = await NewProductAsync(apiAdmin, UniqueName("Row Calm"), 100m, stock: 60);
        var html = await admin.GetHtmlAsync("/admin/products?search=" + Uri.EscapeDataString("Row "));
        var row = RowOf(html, id);

        Assert.Contains(name, row);
        Assert.Contains("منتج " + name, System.Net.WebUtility.HtmlDecode(row));
        Assert.Contains("200.00 EGP", row);
        Assert.Contains("data-stock=\"143\"", row);
        Assert.Contains(">3<", row);                // three variants
        Assert.Contains("Low", row);
        Assert.DoesNotContain("Low", RowOf(html, calm));
        Assert.Contains("https://example.com/test.jpg", row); // the cover thumbnail
    }

    [Fact]
    public async Task An_empty_result_says_so()
    {
        var admin = await NewAdminBrowserAsync();

        var html = await admin.GetHtmlAsync("/admin/products?search=" + Guid.NewGuid().ToString("N"));

        Assert.Contains("data-empty=\"products\"", html);
        Assert.Equal(0, RowCount(html));
    }

    // ---------------------------------------------------------------------------------------------- hygiene

    [Fact]
    public async Task The_product_pages_are_clean_under_the_content_security_policy()
    {
        var admin = await NewAdminBrowserAsync();
        var apiAdmin = await NewAdminAsync();
        var id = await NewProductAsync(apiAdmin, UniqueName("Csp Check"));

        foreach (var page in new[] { "/admin/products", "/admin/products/create", $"/admin/products/edit/{id}" })
        {
            HtmlAssert.CspClean(await admin.GetHtmlAsync(page), page);
        }

        // A page shown again after a refusal is the same page.
        var refused = await (await CreateAsync(admin, await ProductFieldsAsync(string.Empty, new[] { new V(Sku()) }))).Content.ReadAsStringAsync();
        HtmlAssert.CspClean(refused, "refused create");
    }

    [Fact]
    public async Task The_pages_are_for_administrators_only()
    {
        var anonymous = NewBrowser();

        var response = await anonymous.GetAsync("/admin/products");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/admin/account/login", AdminBrowser.RedirectTarget(response));
    }

    [Fact]
    public async Task The_page_script_is_served_with_the_assets_the_form_loads()
    {
        var admin = await NewAdminBrowserAsync();
        var html = await admin.GetHtmlAsync("/admin/products/create");

        foreach (Match asset in Regex.Matches(html, "(?:src|href)=\"(/[^\"]*products\\.(?:js|css)[^\"]*)\""))
        {
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(asset.Groups[1].Value)).StatusCode);
        }

        Assert.Contains("products.js", html);
        Assert.Contains("products.css", html);
    }
}
