using System.Net;
using System.Text.Json.Nodes;

namespace LumaBeauty.IntegrationTests;

/// <summary>XC-6: an order is a snapshot. Admin edits, price changes, archiving and address-book changes never rewrite it.</summary>
public sealed class HistoricalSnapshotTests : CustomerTestBase
{
    public HistoricalSnapshotTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private sealed record Snapshot(ApiSession Admin, TestProduct Product, ApiSession Customer, JsonNode Order);

    /// <summary>800 EGP of goods with a 10 % coupon: subtotal 800, discount 80, free delivery, total 720.</summary>
    private async Task<Snapshot> PlaceSnapshotOrderAsync()
    {
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);
        var product = await CreateProductAsync(admin, price: 400m, stock: 10);
        var coupon = await CreateCouponAsync(admin, NewCouponCode(), usageLimit: 10, percent: 10m);
        var (customer, _) = await NewLoggedInSessionAsync();

        var order = await PlaceOrderOkAsync(customer, new[] { (product.VariantId, 2) }, coupon);

        var item = order["items"]![0]!;
        Assert.Equal(product.NameEn, item["productName"]!["en"]!.GetValue<string>());
        Assert.Equal("أحمر شفاه للاختبار", item["productName"]!["ar"]!.GetValue<string>());
        Assert.Equal("Luma Signature", item["brand"]!.GetValue<string>());
        Assert.Equal(product.Sku, item["variantSku"]!.GetValue<string>());
        Assert.Equal("Ruby Test", item["shadeName"]!["en"]!.GetValue<string>());
        Assert.Equal("ياقوتي", item["shadeName"]!["ar"]!.GetValue<string>());
        Assert.Equal("#7E3F50", item["shadeHex"]!.GetValue<string>());
        Assert.Equal("3.8g", item["size"]!.GetValue<string>());
        Assert.Equal(400m, (decimal)item["unitPrice"]!);
        Assert.Equal(2, item["quantity"]!.GetValue<int>());
        Assert.Equal(800m, (decimal)order["subtotal"]!);
        Assert.Equal(80m, (decimal)order["discountAmount"]!);
        Assert.Equal(0m, (decimal)order["deliveryFee"]!);
        Assert.Equal(720m, (decimal)order["total"]!);
        return new Snapshot(admin, product, customer, order);
    }

    /// <summary>The order as the customer reads it, through the detail endpoint and the history list.</summary>
    private static async Task AssertOrderUnchangedAsync(Snapshot snapshot)
    {
        var id = snapshot.Order["id"]!.GetValue<string>();

        var detail = await snapshot.Customer.Client.GetAsync($"/api/v1/orders/{id}");
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        Assert.Equal(snapshot.Order.ToJsonString(), (await ApiSession.ReadJsonAsync(detail))["order"]!.ToJsonString());

        var history = await snapshot.Customer.Client.GetAsync("/api/v1/customer/orders");
        var listed = Assert.Single(
            (await ApiSession.ReadJsonAsync(history))["orders"]!.AsArray(),
            order => order!["id"]!.GetValue<string>() == id)!;
        Assert.Equal(snapshot.Order.ToJsonString(), listed.ToJsonString());
    }

    [Fact]
    public async Task Editing_a_product_does_not_rewrite_an_existing_order()
    {
        var snapshot = await PlaceSnapshotOrderAsync();
        var otherBrand = await ScalarAsync<string>(
            "SELECT TOP 1 Name FROM Brands WHERE Name <> 'Luma Signature' ORDER BY Name");
        var otherBrandId = await BrandKeyAsync(otherBrand);

        var edit = await EditProductAsync(snapshot.Admin, snapshot.Product.ProductId, node =>
        {
            node["name"] = new JsonObject { ["en"] = "Renamed After Purchase", ["ar"] = "اسم جديد بعد الشراء" };
            node["brandId"] = otherBrandId;
            node["price"] = 999m;
            var variant = node["variants"]![0]!;
            variant["sku"] = $"{snapshot.Product.Sku}-V2";
            variant["shadeName"] = new JsonObject { ["en"] = "Midnight", ["ar"] = "منتصف الليل" };
            variant["shadeHex"] = "#000011";
            variant["size"] = "9g";
            variant["price"] = 999m;
        });
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);

        // Prove the edit really landed before asserting the order ignored it.
        var edited = (await ApiSession.ReadJsonAsync(
            await snapshot.Admin.Client.GetAsync($"/api/v1/admin/products/{snapshot.Product.ProductId}")))["product"]!;
        Assert.Equal("Renamed After Purchase", edited["name"]!["en"]!.GetValue<string>());
        Assert.Equal(999m, (decimal)edited["variants"]![0]!["price"]!);
        Assert.Equal(otherBrand, edited["brand"]!.GetValue<string>());

        await AssertOrderUnchangedAsync(snapshot);

        var orderId = snapshot.Order["id"]!.GetValue<string>();
        Assert.Equal(
            400m,
            await ScalarAsync<decimal>("SELECT UnitPrice FROM OrderItems WHERE OrderId = @id", ("@id", orderId)));
        Assert.Equal(720m, await ScalarAsync<decimal>("SELECT Total FROM Orders WHERE Id = @id", ("@id", orderId)));
        Assert.Equal(
            snapshot.Product.Sku,
            await ScalarAsync<string>("SELECT VariantSku FROM OrderItems WHERE OrderId = @id", ("@id", orderId)));
    }

    [Fact]
    public async Task A_later_price_change_alone_does_not_touch_the_stored_totals()
    {
        var snapshot = await PlaceSnapshotOrderAsync();

        await SetVariantPriceAsync(snapshot.Admin, snapshot.Product, 1m);

        await AssertOrderUnchangedAsync(snapshot);
        var fetched = (await ApiSession.ReadJsonAsync(
            await snapshot.Customer.Client.GetAsync($"/api/v1/orders/{snapshot.Order["id"]!.GetValue<string>()}")))["order"]!;
        Assert.Equal(800m, (decimal)fetched["subtotal"]!);
        Assert.Equal(80m, (decimal)fetched["discountAmount"]!);
        Assert.Equal(720m, (decimal)fetched["total"]!);
        Assert.Equal(400m, (decimal)fetched["items"]![0]!["unitPrice"]!);
    }

    [Fact]
    public async Task Archiving_a_product_keeps_the_order_fully_readable()
    {
        var snapshot = await PlaceSnapshotOrderAsync();

        await snapshot.Admin.RefreshCsrfAsync();
        var archive = await snapshot.Admin.SendAsync(
            HttpMethod.Delete, $"/api/v1/admin/products/{snapshot.Product.ProductId}");
        Assert.Equal(HttpStatusCode.OK, archive.StatusCode);
        var publicRead = await NewSession().Client.GetAsync($"/api/v1/products/{snapshot.Product.ProductId}");
        Assert.Equal(HttpStatusCode.NotFound, publicRead.StatusCode);

        await AssertOrderUnchangedAsync(snapshot);
    }

    [Fact]
    public async Task Editing_the_customer_address_book_does_not_change_the_order_address()
    {
        var (session, _) = await NewLoggedInSessionAsync();
        var address = new
        {
            label = "Home",
            fullName = "Sara Ahmed",
            mobileNumber = "01012345678",
            governorate = "Cairo",
            city = "Nasr City",
            streetAddress = "12 El-Nasr Street, Apt 4",
            buildingApt = "Apt 4",
            deliveryNotes = "Call first",
            isDefault = true
        };

        // The address used at checkout is the one saved in the address book.
        var saved = await session.SendAsync(HttpMethod.Post, "/api/v1/customer/addresses", address);
        Assert.Equal(HttpStatusCode.Created, saved.StatusCode);
        var savedId = (await ApiSession.ReadJsonAsync(saved))["addresses"]![0]!["id"]!.GetValue<string>();

        var order = await PlaceOrderOkAsync(session, new[] { ("var-1-1", 1) });
        var snapshot = order["shippingAddress"]!;
        Assert.Equal("Sara Ahmed", snapshot["fullName"]!.GetValue<string>());
        Assert.Equal("01012345678", snapshot["mobileNumber"]!.GetValue<string>());
        Assert.Equal("Cairo", snapshot["governorate"]!.GetValue<string>());
        Assert.Equal("Nasr City", snapshot["city"]!.GetValue<string>());
        Assert.Equal("12 El-Nasr Street, Apt 4", snapshot["streetAddress"]!.GetValue<string>());
        Assert.Equal("Apt 4", snapshot["buildingApt"]!.GetValue<string>());
        Assert.Equal("Call first", snapshot["deliveryNotes"]!.GetValue<string>());

        // "Edit" the address book entry: the API offers delete + re-create with different values.
        var removed = await session.SendAsync(HttpMethod.Delete, $"/api/v1/customer/addresses/{savedId}");
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        var replacement = await session.SendAsync(HttpMethod.Post, "/api/v1/customer/addresses", new
        {
            label = "Home",
            fullName = "Different Person",
            mobileNumber = "01111111111",
            governorate = "Giza",
            city = "Dokki",
            streetAddress = "A completely different street",
            isDefault = true
        });
        Assert.Equal(HttpStatusCode.Created, replacement.StatusCode);
        var book = (await ApiSession.ReadJsonAsync(await session.Client.GetAsync("/api/v1/customer/addresses")))["addresses"]!.AsArray();
        Assert.Equal("Different Person", Assert.Single(book)!["fullName"]!.GetValue<string>());

        var fetched = await session.Client.GetAsync($"/api/v1/orders/{order["id"]!.GetValue<string>()}");
        var after = (await ApiSession.ReadJsonAsync(fetched))["order"]!["shippingAddress"]!;
        Assert.Equal(snapshot.ToJsonString(), after.ToJsonString());
        Assert.Equal("Sara Ahmed", after["fullName"]!.GetValue<string>());
        Assert.Equal("12 El-Nasr Street, Apt 4", after["streetAddress"]!.GetValue<string>());
        Assert.Equal(
            "Nasr City",
            await ScalarAsync<string>(
                "SELECT AddressCity FROM Orders WHERE Id = @id", ("@id", order["id"]!.GetValue<string>())));
    }
}
