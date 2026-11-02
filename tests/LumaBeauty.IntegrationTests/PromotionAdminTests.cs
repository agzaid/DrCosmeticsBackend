using System.Net;
using System.Text.Json.Nodes;

namespace LumaBeauty.IntegrationTests;

/// <summary>A-38: coupon administration and enforcement at quote and placement, over HTTP.</summary>
public sealed class PromotionAdminTests : AdminTestBase
{
    public PromotionAdminTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private static string UniqueCode(string prefix = "PRM") =>
        prefix + "-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();

    private Task<HttpResponseMessage> PostDiscountAsync(
        ApiSession admin,
        string? code,
        string type = "percentage",
        decimal value = 10m,
        decimal minOrderAmount = 0m,
        decimal? maxDiscount = null,
        DateTime? expiryDate = null,
        int usageLimit = 0,
        bool active = true) =>
        admin.SendAsync(
            HttpMethod.Post,
            "/api/v1/admin/discounts",
            new
            {
                code,
                type,
                value,
                minOrderAmount,
                maxDiscount,
                expiryDate = expiryDate ?? DateTime.UtcNow.AddYears(2),
                usageLimit,
                active
            });

    private async Task<string> CreateTenPercentCouponAsync(ApiSession admin, int usageLimit = 0)
    {
        var code = UniqueCode();
        var response = await PostDiscountAsync(admin, code, usageLimit: usageLimit);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return code;
    }

    private async Task<JsonNode?> ListedDiscountAsync(ApiSession admin, string code)
    {
        var response = await admin.Client.GetAsync("/api/v1/admin/discounts");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var discounts = (await ApiSession.ReadJsonAsync(response))["discounts"]!.AsArray();
        return discounts.SingleOrDefault(discount => discount!["code"]!.GetValue<string>() == code);
    }

    private Task ExpireAsync(string code) =>
        ExecuteSqlAsync(
            "UPDATE DiscountCodes SET ExpiryDateUtc = DATEADD(day, -1, SYSUTCDATETIME()) WHERE Code = @code",
            ("@code", code));

    private Task<int> RedemptionCountAsync(string code) =>
        ScalarAsync<int>("SELECT COUNT(*) FROM DiscountRedemptions WHERE Code = @code", ("@code", code));

    private async Task<(ApiSession Buyer, JsonNode Quote, string Token)> QuoteAsync(
        (string VariantId, int Quantity)[] items, string? code)
    {
        var (buyer, _) = await NewLoggedInSessionAsync();
        var response = await buyer.QuoteAsync(items, code);
        return (buyer, response["quote"]!, response["quoteToken"]!.GetValue<string>());
    }

    private static string[] IssueCodes(JsonNode quote) =>
        quote["issues"]!.AsArray().Select(issue => issue!["code"]!.GetValue<string>()).ToArray();

    // ------------------------------------------------------------ creation

    [Fact]
    public async Task Created_code_is_trimmed_and_upper_cased_listed_and_applies_regardless_of_input_case()
    {
        var admin = await NewAdminAsync();
        var code = UniqueCode("SPRING");
        var expiry = DateTime.UtcNow.AddMonths(6);

        var response = await PostDiscountAsync(
            admin, $"  {code.ToLowerInvariant()}  ", value: 20m, minOrderAmount: 100m, maxDiscount: 200m,
            expiryDate: expiry, usageLimit: 100);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await ApiSession.ReadJsonAsync(response))["discount"]!;
        Assert.Equal(code, created["code"]!.GetValue<string>());
        Assert.Equal("percentage", created["type"]!.GetValue<string>());
        Assert.Equal(20m, (decimal)created["value"]!);
        Assert.Equal(0, created["currentUsage"]!.GetValue<int>());
        Assert.True(created["active"]!.GetValue<bool>());

        var listed = await ListedDiscountAsync(admin, code);
        Assert.NotNull(listed);
        Assert.Equal(100m, (decimal)listed!["minOrderAmount"]!);
        Assert.Equal(200m, (decimal)listed["maxDiscount"]!);
        Assert.Equal(100, listed["usageLimit"]!.GetValue<int>());
        Assert.Equal(0, listed["currentUsage"]!.GetValue<int>());
        Assert.True(Math.Abs((listed["expiryDate"]!.GetValue<DateTime>().ToUniversalTime() - expiry).TotalSeconds) < 1);

        // Applies to a quote typed in any case: 20% of 380 = 76.
        var variantId = await NewVariantAsync();
        var (_, quote, _) = await QuoteAsync(new[] { (variantId, 1) }, code.ToLowerInvariant());
        Assert.Equal(code, quote["appliedDiscountCode"]!.GetValue<string>());
        Assert.Equal(76m, (decimal)quote["discountAmount"]!);
        Assert.Empty(quote["issues"]!.AsArray());
    }

    [Fact]
    public async Task Duplicate_code_is_rejected_case_insensitively_and_the_original_is_untouched()
    {
        var admin = await NewAdminAsync();
        var code = await CreateTenPercentCouponAsync(admin);

        var duplicate = await PostDiscountAsync(admin, code.ToLowerInvariant(), type: "fixed", value: 99m);

        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal("DuplicateDiscountCode", ErrorCodeOf(await ApiSession.ReadJsonAsync(duplicate)));

        var all = (await ApiSession.ReadJsonAsync(await admin.Client.GetAsync("/api/v1/admin/discounts")))["discounts"]!.AsArray();
        var matches = all.Where(discount => discount!["code"]!.GetValue<string>() == code).ToArray();
        var original = Assert.Single(matches)!;
        Assert.Equal("percentage", original["type"]!.GetValue<string>());
        Assert.Equal(10m, (decimal)original["value"]!);
    }

    [Theory]
    [InlineData("code")]
    [InlineData("type")]
    [InlineData("value-zero")]
    [InlineData("percentage-over-100")]
    [InlineData("min-negative")]
    [InlineData("max-negative")]
    [InlineData("limit-negative")]
    [InlineData("expiry-past")]
    public async Task Invalid_definitions_are_rejected_with_the_offending_field_and_create_nothing(string fault)
    {
        var admin = await NewAdminAsync();
        var code = UniqueCode("BAD");
        var before = (await ApiSession.ReadJsonAsync(await admin.Client.GetAsync("/api/v1/admin/discounts")))["discounts"]!.AsArray().Count;

        var (field, response) = fault switch
        {
            "code" => ("code", await PostDiscountAsync(admin, "   ")),
            "type" => ("type", await PostDiscountAsync(admin, code, type: "bogus")),
            "value-zero" => ("value", await PostDiscountAsync(admin, code, value: 0m)),
            "percentage-over-100" => ("value", await PostDiscountAsync(admin, code, value: 100.01m)),
            "min-negative" => ("minOrderAmount", await PostDiscountAsync(admin, code, minOrderAmount: -1m)),
            "max-negative" => ("maxDiscount", await PostDiscountAsync(admin, code, maxDiscount: -1m)),
            "limit-negative" => ("usageLimit", await PostDiscountAsync(admin, code, usageLimit: -1)),
            "expiry-past" => ("expiryDate", await PostDiscountAsync(admin, code, expiryDate: DateTime.UtcNow.AddMinutes(-1))),
            _ => throw new ArgumentOutOfRangeException(nameof(fault), fault, null)
        };

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await ApiSession.ReadJsonAsync(response);
        Assert.Equal("ValidationFailed", ErrorCodeOf(body));
        Assert.NotNull(body["errors"]![field]);

        var after = (await ApiSession.ReadJsonAsync(await admin.Client.GetAsync("/api/v1/admin/discounts")))["discounts"]!.AsArray().Count;
        Assert.Equal(before, after);
    }

    [Fact]
    public async Task Percentage_of_exactly_100_and_a_fixed_value_above_100_are_accepted()
    {
        var admin = await NewAdminAsync();

        var full = await PostDiscountAsync(admin, UniqueCode(), value: 100m);
        var fixedBig = await PostDiscountAsync(admin, UniqueCode(), type: "fixed", value: 250m);

        Assert.Equal(HttpStatusCode.Created, full.StatusCode);
        Assert.Equal(HttpStatusCode.Created, fixedBig.StatusCode);
    }

    [Fact]
    public async Task Customer_cannot_create_or_archive_coupons()
    {
        var admin = await NewAdminAsync();
        var existing = await CreateTenPercentCouponAsync(admin);
        var (customer, _) = await NewLoggedInSessionAsync();
        await customer.RefreshCsrfAsync();
        var attempted = UniqueCode("NOPE");

        var create = await customer.SendAsync(
            HttpMethod.Post, "/api/v1/admin/discounts",
            new { code = attempted, type = "percentage", value = 10m, minOrderAmount = 0m, expiryDate = DateTime.UtcNow.AddYears(1), usageLimit = 0, active = true });
        var archive = await customer.SendAsync(HttpMethod.Delete, $"/api/v1/admin/discounts/{existing}");

        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, archive.StatusCode);
        Assert.Null(await ListedDiscountAsync(admin, attempted));
        Assert.True((await ListedDiscountAsync(admin, existing))!["active"]!.GetValue<bool>());
    }

    // ------------------------------------------------------------ enforcement

    [Fact]
    public async Task Expired_coupon_is_ignored_at_quote_and_cannot_discount_a_stale_quote_at_placement()
    {
        var admin = await NewAdminAsync();
        var code = await CreateTenPercentCouponAsync(admin);
        var variantId = await NewVariantAsync();
        var items = new[] { (variantId, 1) };

        // A quote taken while the coupon is live: 380 - 38 + 50 = 392.
        var (staleBuyer, liveQuote, staleToken) = await QuoteAsync(items, code);
        Assert.Equal(38m, (decimal)liveQuote["discountAmount"]!);
        Assert.Equal(392m, (decimal)liveQuote["total"]!);

        await ExpireAsync(code);
        var stockBefore = await StockOfAsync(variantId);
        var ordersBefore = await OrderCountAsync();

        // Quote: the code is named as inapplicable, the cart is still priced without it.
        var (freshBuyer, expiredQuote, freshToken) = await QuoteAsync(items, code);
        Assert.Contains("CouponNotApplicable", IssueCodes(expiredQuote));
        Assert.Equal(0m, (decimal)expiredQuote["discountAmount"]!);
        Assert.Null(expiredQuote["appliedDiscountCode"]);
        Assert.Equal(430m, (decimal)expiredQuote["total"]!);

        // Placement with the stale (discounted) token is refused: nothing is deducted or redeemed.
        var stale = await staleBuyer.PlaceOrderAsync(staleToken, NewIdempotencyKey(), items, code);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var staleBody = await ApiSession.ReadJsonAsync(stale);
        Assert.Equal("QuoteChanged", ErrorCodeOf(staleBody));
        Assert.Contains(
            "discountCode",
            staleBody["context"]!["changedFields"]!.AsArray().Select(field => field!.GetValue<string>()));
        Assert.Equal(stockBefore, await StockOfAsync(variantId));
        Assert.Equal(ordersBefore, await OrderCountAsync());
        Assert.Equal(0, await CouponUsageAsync(code));

        // Placement with a fresh quote still naming the expired code: the order is placed WITHOUT discount.
        var placed = await freshBuyer.PlaceOrderAsync(freshToken, NewIdempotencyKey(), items, code);
        Assert.Equal(HttpStatusCode.Created, placed.StatusCode);
        var order = (await ApiSession.ReadJsonAsync(placed))["order"]!;
        Assert.Equal(430m, (decimal)order["total"]!);
        Assert.Equal(0m, (decimal)order["discountAmount"]!);
        Assert.Null(order["discountCode"]);
        Assert.Equal(0, await CouponUsageAsync(code));
        Assert.Equal(0, await RedemptionCountAsync(code));
        Assert.Equal(0, (await ListedDiscountAsync(admin, code))!["currentUsage"]!.GetValue<int>());
    }

    [Fact]
    public async Task Exhausted_coupon_is_ignored_at_quote_and_cannot_discount_a_stale_quote_at_placement()
    {
        var admin = await NewAdminAsync();
        var code = await CreateTenPercentCouponAsync(admin, usageLimit: 1);
        var variantId = await NewVariantAsync();
        var items = new[] { (variantId, 1) };

        // Both buyers quote while one use is left.
        var (firstBuyer, _, firstToken) = await QuoteAsync(items, code);
        var (secondBuyer, _, secondToken) = await QuoteAsync(items, code);

        var first = await firstBuyer.PlaceOrderAsync(firstToken, NewIdempotencyKey(), items, code);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var firstOrder = (await ApiSession.ReadJsonAsync(first))["order"]!;
        Assert.Equal(392m, (decimal)firstOrder["total"]!);
        Assert.Equal(code, firstOrder["discountCode"]!.GetValue<string>());
        Assert.Equal(1, await CouponUsageAsync(code));

        var stockBefore = await StockOfAsync(variantId);
        var ordersBefore = await OrderCountAsync();

        // Placement with the second buyer's stale discounted token is refused.
        var stale = await secondBuyer.PlaceOrderAsync(secondToken, NewIdempotencyKey(), items, code);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("QuoteChanged", ErrorCodeOf(await ApiSession.ReadJsonAsync(stale)));
        Assert.Equal(stockBefore, await StockOfAsync(variantId));
        Assert.Equal(ordersBefore, await OrderCountAsync());
        Assert.Equal(1, await CouponUsageAsync(code));

        // A fresh quote names the limit; the order that follows is placed without discount.
        var (thirdBuyer, exhaustedQuote, freshToken) = await QuoteAsync(items, code);
        Assert.Contains("CouponNotApplicable", IssueCodes(exhaustedQuote));
        Assert.Contains(
            "limit",
            exhaustedQuote["issues"]![0]!["message"]!.GetValue<string>(),
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0m, (decimal)exhaustedQuote["discountAmount"]!);
        Assert.Equal(430m, (decimal)exhaustedQuote["total"]!);

        var placed = await thirdBuyer.PlaceOrderAsync(freshToken, NewIdempotencyKey(), items, code);
        Assert.Equal(HttpStatusCode.Created, placed.StatusCode);
        var order = (await ApiSession.ReadJsonAsync(placed))["order"]!;
        Assert.Equal(430m, (decimal)order["total"]!);
        Assert.Null(order["discountCode"]);

        Assert.Equal(1, await CouponUsageAsync(code));
        Assert.Equal(1, await RedemptionCountAsync(code));
    }

    [Fact]
    public async Task Usage_increments_exactly_once_per_placed_order_and_a_replay_does_not_count_twice()
    {
        var admin = await NewAdminAsync();
        var code = await CreateTenPercentCouponAsync(admin);
        var variantId = await NewVariantAsync();
        var items = new[] { (variantId, 1) };

        var (buyer, _, token) = await QuoteAsync(items, code);
        var key = NewIdempotencyKey();

        var first = await buyer.PlaceOrderAsync(token, key, items, code);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var firstOrder = (await ApiSession.ReadJsonAsync(first))["order"]!;
        var firstOrderId = firstOrder["id"]!.GetValue<string>();
        Assert.Equal(1, await CouponUsageAsync(code));
        Assert.Equal(1, await RedemptionCountAsync(code));
        Assert.Equal(
            38m,
            await ScalarAsync<decimal>(
                "SELECT Amount FROM DiscountRedemptions WHERE Code = @code AND OrderId = @id",
                ("@code", code), ("@id", firstOrderId)));

        var replay = await buyer.PlaceOrderAsync(token, key, items, code);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(firstOrderId, (await ApiSession.ReadJsonAsync(replay))["order"]!["id"]!.GetValue<string>());
        Assert.Equal(1, await CouponUsageAsync(code));
        Assert.Equal(1, await RedemptionCountAsync(code));

        // A second, distinct order is a second use.
        var (secondBuyer, _, secondToken) = await QuoteAsync(items, code);
        var second = await secondBuyer.PlaceOrderAsync(secondToken, NewIdempotencyKey(), items, code);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(2, await CouponUsageAsync(code));
        Assert.Equal(2, await RedemptionCountAsync(code));
        Assert.Equal(2, (await ListedDiscountAsync(admin, code))!["currentUsage"]!.GetValue<int>());
    }

    [Fact]
    public async Task Refused_order_does_not_consume_the_coupon()
    {
        var admin = await NewAdminAsync();
        var code = await CreateTenPercentCouponAsync(admin);
        var variantId = await NewVariantAsync(stock: 2);
        var items = new[] { (variantId, 3) };

        // The quote prices the cart and flags the shortage; it does not redeem anything.
        var (buyer, quote, token) = await QuoteAsync(items, code);
        Assert.Contains("InsufficientStock", IssueCodes(quote));
        Assert.Equal(0, await CouponUsageAsync(code));

        var response = await buyer.PlaceOrderAsync(token, NewIdempotencyKey(), items, code);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("InsufficientStock", ErrorCodeOf(await ApiSession.ReadJsonAsync(response)));
        Assert.Equal(2, await StockOfAsync(variantId));
        Assert.Equal(0, await CouponUsageAsync(code));
        Assert.Equal(0, await RedemptionCountAsync(code));
    }

    // ------------------------------------------------------------ archive

    [Fact]
    public async Task Archiving_stops_new_use_but_keeps_the_row_the_redemption_and_the_old_orders_reference()
    {
        var admin = await NewAdminAsync();
        var code = await CreateTenPercentCouponAsync(admin);
        var variantId = await NewVariantAsync();
        var items = new[] { (variantId, 1) };

        var placed = await PlaceOrderAsync(items, code);
        Assert.Equal(392m, placed.Total);

        var archive = await admin.SendAsync(HttpMethod.Delete, $"/api/v1/admin/discounts/{code.ToLowerInvariant()}");
        Assert.Equal(HttpStatusCode.OK, archive.StatusCode);
        var archived = (await ApiSession.ReadJsonAsync(archive))["discount"]!;
        Assert.Equal(code, archived["code"]!.GetValue<string>());
        Assert.False(archived["active"]!.GetValue<bool>());

        // Row, usage and redemption survive; the list shows it inactive.
        var listed = await ListedDiscountAsync(admin, code);
        Assert.NotNull(listed);
        Assert.False(listed!["active"]!.GetValue<bool>());
        Assert.Equal(1, listed["currentUsage"]!.GetValue<int>());
        Assert.Equal(1, await RedemptionCountAsync(code));

        // The historical order still names the code and its discount.
        var order = await ReadOrderAsync(placed.Buyer, placed.OrderId);
        Assert.Equal(code, order["discountCode"]!.GetValue<string>());
        Assert.Equal(38m, (decimal)order["discountAmount"]!);
        Assert.Equal(392m, (decimal)order["total"]!);

        // New use is refused at quote.
        var (_, quote, _) = await QuoteAsync(items, code);
        Assert.Contains("CouponNotApplicable", IssueCodes(quote));
        Assert.Equal(0m, (decimal)quote["discountAmount"]!);
        Assert.Equal(1, await CouponUsageAsync(code));

        // Archiving twice is harmless; an unknown code is a 404.
        var again = await admin.SendAsync(HttpMethod.Delete, $"/api/v1/admin/discounts/{code}");
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.False((await ListedDiscountAsync(admin, code))!["active"]!.GetValue<bool>());
        var unknown = await admin.SendAsync(HttpMethod.Delete, "/api/v1/admin/discounts/NO-SUCH-CODE-ZZ");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task Coupon_created_inactive_never_applies()
    {
        var admin = await NewAdminAsync();
        var code = UniqueCode("OFF");
        Assert.Equal(HttpStatusCode.Created, (await PostDiscountAsync(admin, code, active: false)).StatusCode);

        var variantId = await NewVariantAsync();
        var (_, quote, _) = await QuoteAsync(new[] { (variantId, 1) }, code);

        Assert.Contains("CouponNotApplicable", IssueCodes(quote));
        Assert.Equal(0m, (decimal)quote["discountAmount"]!);
        Assert.False((await ListedDiscountAsync(admin, code))!["active"]!.GetValue<bool>());
    }
}
