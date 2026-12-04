using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using LumaBeauty.Application.Administration;
using LumaBeauty.IntegrationTests.Infrastructure;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// The scraper as the React administration client uses it (/api/v1/admin/scraper). The other shops' pages are scripted
/// and nothing is ever fetched. "Apply all" acts on every linked variant of the shop, so this class owns its database
/// and that test starts from an empty scraper; every other test finds its own rows by a token in the SKU.
/// </summary>
public sealed class AdminScraperApiTests : AdminTestBase
{
    private const string Root = "/api/v1/admin/scraper";

    // Every sign-in counts against the sign-in rate limit: one administrator serves all the tests of a host.
    private static readonly ConditionalWeakTable<LumaBeautyApiFixture, Task<ApiSession>> AdminByHost = new();

    public AdminScraperApiTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private Task<ApiSession> AdminAsync() => AdminByHost.GetValue(Fixture, _ => NewAdminAsync());

    private static string Token() => Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();

    private static string ShopUrl() => $"https://shop.example/p/{Guid.NewGuid():N}";

    /// <summary>One product (priced 100) with <paramref name="count"/> variants SCA-{token}-{n}; a search for the token finds exactly them.</summary>
    private async Task<(string Id, string Sku)[]> NewVariantsAsync(ApiSession admin, string token, int count)
    {
        var variants = Enumerable.Range(0, count).Select(index => VariantPayload(null, $"SCA-{token}-{index}", 100m, 10)).ToArray();
        var product = await CreateProductAsync(admin, UniqueName("Serum"), 100m, variants);
        var created = product["variants"]!.AsArray().ToDictionary(
            variant => variant!["sku"]!.GetValue<string>(), variant => variant!["id"]!.GetValue<string>());
        return Enumerable.Range(0, count).Select(index => (created[$"SCA-{token}-{index}"], $"SCA-{token}-{index}")).ToArray();
    }

    private async Task<string> NewSingleVariantAsync(ApiSession admin) => (await NewVariantsAsync(admin, Token(), 1))[0].Id;

    private static async Task<JsonNode> BodyOfAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"expected {expected}, got {(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    private static Task<JsonNode> OkAsync(HttpResponseMessage response) => BodyOfAsync(response, HttpStatusCode.OK);

    private static decimal Number(JsonNode? node) => (decimal)node!;

    private async Task<JsonNode> LinkAsync(ApiSession admin, string variantId, string url) =>
        await OkAsync(await admin.SendAsync(HttpMethod.Put, $"{Root}/{variantId}/link", new { url }));

    private async Task<JsonNode> CheckAsync(ApiSession admin, string variantId) =>
        await OkAsync(await admin.SendAsync(HttpMethod.Post, $"{Root}/{variantId}/check"));

    private Task<HttpResponseMessage> ApplyAsync(ApiSession admin, string variantId, decimal decrease = 0m) =>
        admin.SendAsync(HttpMethod.Post, $"{Root}/{variantId}/apply", new { decrease });

    /// <summary>Links the variant to a scripted page that shows the price, reads it once, and returns the check's answer.</summary>
    private async Task<JsonNode> LinkAndCheckAsync(ApiSession admin, string variantId, decimal price, string currency = "EGP")
    {
        var url = ShopUrl();
        Fixture.PriceFetcher.Page(url, price, currency);
        await LinkAsync(admin, variantId, url);
        return await CheckAsync(admin, variantId);
    }

    private async Task<JsonNode[]> ListAsync(ApiSession admin, string query)
    {
        var body = await OkAsync(await admin.Client.GetAsync($"{Root}?{query}"));
        return body["rows"]!.AsArray().Select(row => row!).ToArray();
    }

    private static string[] SkusOf(IEnumerable<JsonNode> rows) => rows.Select(row => row["sku"]!.GetValue<string>()).ToArray();

    private Task<decimal> PriceOfAsync(string variantId) =>
        ScalarAsync<decimal>("SELECT Price FROM ProductVariants WHERE Id = @id", ("@id", variantId));

    private Task<int> LinkCountAsync(string variantId) =>
        ScalarAsync<int>("SELECT COUNT(*) FROM CompetitorLinks WHERE VariantId = @id", ("@id", variantId));

    private Task<int> ReadingCountAsync(string variantId) =>
        ScalarAsync<int>("SELECT COUNT(*) FROM CompetitorPrices WHERE VariantId = @id", ("@id", variantId));

    [Fact]
    public async Task Only_an_administrator_may_use_the_scraper_and_a_forbidden_caller_never_triggers_a_fetch()
    {
        var admin = await AdminAsync();
        var variant = (await NewVariantsAsync(admin, Token(), 1))[0].Id;
        var url = ShopUrl();
        Fixture.PriceFetcher.Page(url, 90m);
        await LinkAsync(admin, variant, url);

        var (customer, _) = await NewLoggedInSessionAsync();
        await customer.RefreshCsrfAsync();
        var visitor = NewSession();
        await visitor.RefreshCsrfAsync();

        var requests = new (HttpMethod Method, string Path, object? Body)[]
        {
            (HttpMethod.Get, Root, null),
            (HttpMethod.Get, $"{Root}/targets", null),
            (HttpMethod.Put, $"{Root}/{variant}/link", new { url = ShopUrl() }),
            (HttpMethod.Delete, $"{Root}/{variant}/link", null),
            (HttpMethod.Post, $"{Root}/{variant}/check", null),
            (HttpMethod.Post, $"{Root}/{variant}/apply", new { decrease = 0 }),
            (HttpMethod.Post, $"{Root}/apply-all", new { decrease = 0 })
        };

        foreach (var (method, path, body) in requests)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.SendAsync(method, path, body)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await customer.SendAsync(method, path, body)).StatusCode);
        }

        Assert.DoesNotContain(FakePriceFetcher.Key(url), Fixture.PriceFetcher.Requests);
        Assert.Equal(0, await ReadingCountAsync(variant));
        Assert.Equal(1, await LinkCountAsync(variant));
    }

    [Fact]
    public async Task A_variant_is_linked_checked_found_in_the_list_and_its_price_applied()
    {
        var admin = await AdminAsync();
        var token = Token();
        var variant = (await NewVariantsAsync(admin, token, 1))[0];
        var url = ShopUrl();
        Fixture.PriceFetcher.Page(url, 90m);

        var linked = await LinkAsync(admin, variant.Id, url);
        Assert.False(linked["removed"]!.GetValue<bool>());
        var linkedRow = linked["row"]!;
        Assert.Equal(FakePriceFetcher.Key(url), linkedRow["url"]!.GetValue<string>());
        Assert.Equal(variant.Sku, linkedRow["sku"]!.GetValue<string>());
        Assert.Equal(100m, Number(linkedRow["price"]));
        Assert.Null(linkedRow["latest"]);
        Assert.Null(linkedRow["gap"]);
        Assert.False(linkedRow["canApply"]!.GetValue<bool>());

        var checkedPrice = await CheckAsync(admin, variant.Id);
        Assert.True(checkedPrice["found"]!.GetValue<bool>());
        Assert.False(string.IsNullOrWhiteSpace(checkedPrice["message"]!.GetValue<string>()));
        var row = checkedPrice["row"]!;
        Assert.Equal(90m, Number(row["latest"]!["price"]));
        Assert.Equal("EGP", row["latest"]!["currency"]!.GetValue<string>());
        Assert.Equal(-0.1m, Number(row["gap"]));
        Assert.True(row["canApply"]!.GetValue<bool>());
        Assert.NotNull(row["lastCheckedAtUtc"]);
        Assert.Null(row["lastError"]);

        Assert.Equal(new[] { variant.Sku }, SkusOf(await ListAsync(admin, $"search={token}&state=cheaper")));
        Assert.Empty(await ListAsync(admin, $"search={token}&state=dearer"));

        var applied = await OkAsync(await ApplyAsync(admin, variant.Id, 5m));
        Assert.Equal(100m, Number(applied["applied"]!["previousPrice"]));
        Assert.Equal(85m, Number(applied["applied"]!["newPrice"]));
        Assert.Equal(85m, Number(applied["row"]!["price"]));
        Assert.Equal(85m, Number(applied["row"]!["latest"]!["appliedPrice"]));
        Assert.NotNull(applied["row"]!["latest"]!["appliedAtUtc"]);
        Assert.Equal(85m, await PriceOfAsync(variant.Id));

        // The history is the same row plus what was read.
        var history = await OkAsync(await admin.Client.GetAsync($"{Root}/{variant.Id}/history"));
        Assert.Equal(85m, Number(history["row"]!["price"]));
        Assert.Equal(90m, Number(Assert.Single(history["readings"]!.AsArray())!["price"]));
    }

    [Fact]
    public async Task A_check_that_fails_is_an_answer_and_a_later_good_check_clears_it()
    {
        var admin = await AdminAsync();
        var token = Token();
        var variant = (await NewVariantsAsync(admin, token, 1))[0];
        var url = ShopUrl();
        Fixture.PriceFetcher.Fails(url, PriceFetchStatus.Refused);
        await LinkAsync(admin, variant.Id, url);

        var failed = await CheckAsync(admin, variant.Id);

        Assert.False(failed["found"]!.GetValue<bool>());
        var failedRow = failed["row"]!;
        Assert.Equal("Refused", failedRow["lastErrorKind"]!.GetValue<string>());
        Assert.False(string.IsNullOrWhiteSpace(failedRow["lastError"]!.GetValue<string>()));
        Assert.NotNull(failedRow["lastCheckedAtUtc"]);
        Assert.Null(failedRow["latest"]);
        Assert.Equal(new[] { variant.Sku }, SkusOf(await ListAsync(admin, $"search={token}&state=failed")));

        Fixture.PriceFetcher.Page(url, 90m);
        var recovered = await CheckAsync(admin, variant.Id);

        Assert.True(recovered["found"]!.GetValue<bool>());
        Assert.Null(recovered["row"]!["lastError"]);
        Assert.Null(recovered["row"]!["lastErrorKind"]);
        Assert.Empty(await ListAsync(admin, $"search={token}&state=failed"));
    }

    [Theory]
    [InlineData("http://127.0.0.1/p")]
    [InlineData("http://10.0.0.5/p")]
    [InlineData("ftp://shop.example/p")]
    public async Task An_address_that_is_not_a_public_web_page_is_refused_and_nothing_is_stored(string address)
    {
        var admin = await AdminAsync();
        var variant = await NewSingleVariantAsync(admin);

        var response = await admin.SendAsync(HttpMethod.Put, $"{Root}/{variant}/link", new { url = address });

        var problem = await BodyOfAsync(response, HttpStatusCode.BadRequest);
        Assert.Equal("ValidationFailed", ErrorCodeOf(problem));
        Assert.NotEmpty(problem["errors"]!["url"]!.AsArray());
        Assert.Equal(0, await LinkCountAsync(variant));
        Assert.DoesNotContain(address, Fixture.PriceFetcher.Requests);
    }

    [Fact]
    public async Task A_link_is_removed_by_delete_or_by_a_blank_address_and_what_does_not_exist_is_not_found()
    {
        var admin = await AdminAsync();
        var variant = await NewSingleVariantAsync(admin);

        await LinkAsync(admin, variant, ShopUrl());
        Assert.Equal(1, await LinkCountAsync(variant));

        var removed = await OkAsync(await admin.SendAsync(HttpMethod.Delete, $"{Root}/{variant}/link"));
        Assert.True(removed["removed"]!.GetValue<bool>());
        Assert.Null(removed["row"]!["url"]);
        Assert.Equal(0, await LinkCountAsync(variant));

        var again = await OkAsync(await admin.SendAsync(HttpMethod.Delete, $"{Root}/{variant}/link"));
        Assert.False(again["removed"]!.GetValue<bool>());

        await LinkAsync(admin, variant, ShopUrl());
        var blank = await LinkAsync(admin, variant, string.Empty);
        Assert.True(blank["removed"]!.GetValue<bool>());
        Assert.Null(blank["row"]!["url"]);
        Assert.Equal(0, await LinkCountAsync(variant));

        // Checking a variant nobody linked has nothing to read.
        var unlinked = await BodyOfAsync(
            await admin.SendAsync(HttpMethod.Post, $"{Root}/{variant}/check"), HttpStatusCode.NotFound);
        Assert.Equal("NotFound", ErrorCodeOf(unlinked));

        const string unknown = "no-such-variant";
        var requests = new (HttpMethod Method, string Path, object? Body)[]
        {
            (HttpMethod.Put, $"{Root}/{unknown}/link", new { url = ShopUrl() }),
            (HttpMethod.Post, $"{Root}/{unknown}/check", null),
            (HttpMethod.Get, $"{Root}/{unknown}/history", null)
        };
        foreach (var (method, path, body) in requests)
        {
            var missing = await BodyOfAsync(await admin.SendAsync(method, path, body), HttpStatusCode.NotFound);
            Assert.Equal("NotFound", ErrorCodeOf(missing));
        }
    }

    [Fact]
    public async Task A_price_that_cannot_be_applied_is_refused_with_a_client_error_and_the_price_is_left_alone()
    {
        var admin = await AdminAsync();
        var variants = await NewVariantsAsync(admin, Token(), 3);
        var (unread, usd, good) = (variants[0].Id, variants[1].Id, variants[2].Id);
        await LinkAsync(admin, unread, ShopUrl());
        var usdRow = (await LinkAndCheckAsync(admin, usd, 95m, "USD"))["row"]!;
        await LinkAndCheckAsync(admin, good, 90m);

        // Nothing was read yet.
        var noReading = await ApplyAsync(admin, unread);
        Assert.InRange((int)noReading.StatusCode, 400, 499);
        Assert.False(string.IsNullOrEmpty(ErrorCodeOf(await ApiSession.ReadJsonAsync(noReading))));
        Assert.Equal(100m, await PriceOfAsync(unread));

        // A reading in another currency says nothing about our price.
        Assert.Equal("USD", usdRow["latest"]!["currency"]!.GetValue<string>());
        Assert.False(usdRow["canApply"]!.GetValue<bool>());
        Assert.Null(usdRow["gap"]);
        var dollars = await ApplyAsync(admin, usd);
        Assert.InRange((int)dollars.StatusCode, 400, 499);
        Assert.Equal(100m, await PriceOfAsync(usd));

        // A reduction below nothing is a validation problem on its own field, not a server error.
        var negative = await BodyOfAsync(await ApplyAsync(admin, good, -1m), HttpStatusCode.BadRequest);
        Assert.Equal("ValidationFailed", ErrorCodeOf(negative));
        Assert.NotEmpty(negative["errors"]!["decrease"]!.AsArray());
        Assert.Equal(100m, await PriceOfAsync(good));
    }

    [Fact]
    public async Task Apply_all_sets_every_eligible_price_and_leaves_the_rest_alone()
    {
        await ExecuteSqlAsync(
            "UPDATE CompetitorLinks SET LastPriceId = NULL; DELETE FROM CompetitorPrices; DELETE FROM CompetitorLinks;");
        var admin = await AdminAsync();
        // Applying a price moves the whole product, so the two candidates live in products of their own.
        var (cheaper, dollars) = (await NewSingleVariantAsync(admin), await NewSingleVariantAsync(admin));
        await LinkAndCheckAsync(admin, cheaper, 90m);
        await LinkAndCheckAsync(admin, dollars, 95m, "USD");

        var response = await OkAsync(await admin.SendAsync(HttpMethod.Post, $"{Root}/apply-all", new { decrease = 5 }));

        Assert.Equal(1, response["summary"]!["applied"]!.GetValue<int>());
        Assert.Equal(85m, await PriceOfAsync(cheaper));
        Assert.Equal(100m, await PriceOfAsync(dollars));

        var negative = await BodyOfAsync(
            await admin.SendAsync(HttpMethod.Post, $"{Root}/apply-all", new { decrease = -1 }), HttpStatusCode.BadRequest);
        Assert.Equal("ValidationFailed", ErrorCodeOf(negative));
        Assert.NotEmpty(negative["errors"]!["decrease"]!.AsArray());
    }

    [Fact]
    public async Task The_list_is_paged_and_the_targets_are_exactly_the_linked_variants()
    {
        var admin = await AdminAsync();
        var token = Token();
        var variants = await NewVariantsAsync(admin, token, 3);
        await LinkAsync(admin, variants[0].Id, ShopUrl());
        await LinkAsync(admin, variants[1].Id, ShopUrl());

        var first = await OkAsync(await admin.Client.GetAsync($"{Root}?search={token}&pageSize=1&page=1"));
        var second = await OkAsync(await admin.Client.GetAsync($"{Root}?search={token}&pageSize=1&page=2"));

        Assert.Equal(3, first["total"]!.GetValue<int>());
        Assert.Equal(3, first["totalPages"]!.GetValue<int>());
        Assert.Equal(1, first["pageSize"]!.GetValue<int>());
        Assert.Equal(2, second["page"]!.GetValue<int>());
        var paged = SkusOf(first["rows"]!.AsArray().Select(row => row!).Concat(second["rows"]!.AsArray().Select(row => row!)));
        Assert.Equal(2, paged.Distinct().Count());
        Assert.Subset(variants.Select(variant => variant.Sku).ToHashSet(), paged.ToHashSet());

        Assert.Equal(2, SkusOf(await ListAsync(admin, $"search={token}&state=linked")).Length);
        Assert.Equal(new[] { variants[2].Sku }, SkusOf(await ListAsync(admin, $"search={token}&state=unlinked")));

        var targets = await OkAsync(await admin.Client.GetAsync($"{Root}/targets"));
        var labelled = targets["targets"]!.AsArray()
            .Where(target => target!["label"]!.GetValue<string>().Contains(token))
            .ToDictionary(target => target!["variantId"]!.GetValue<string>(), target => target!["label"]!.GetValue<string>());
        Assert.Equal(
            new Dictionary<string, string>
            {
                [variants[0].Id] = variants[0].Sku,
                [variants[1].Id] = variants[1].Sku
            },
            labelled);
    }
}
