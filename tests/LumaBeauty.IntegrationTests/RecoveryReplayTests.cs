using System.Net;
using System.Text.Json.Nodes;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// A-19 / XC-2 / RF-2: a commit whose response the client never saw is recoverable. The retry returns the SAME
/// order, even after stock, price and coupon state changed (D-IDEM-4: replay precedes every re-check).
/// </summary>
public sealed class RecoveryReplayTests : CustomerTestBase
{
    public RecoveryReplayTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    /// <summary>Changes the world so that a brand-new attempt for the same cart could no longer succeed.</summary>
    private async Task BreakTheWorldAsync(ApiSession admin, TestProduct product)
    {
        await SetVariantPriceAsync(admin, product, 999m);
        await SetStockAsync(product.VariantId, 0);
    }

    [Fact]
    public async Task Customer_retry_after_a_lost_response_returns_the_same_order_after_stock_and_price_changed()
    {
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);
        var product = await CreateProductAsync(admin, price: 200m, stock: 3);
        var items = new[] { (product.VariantId, 1) };

        var (customer, _) = await NewLoggedInSessionAsync();
        var token = (await customer.QuoteAsync(items))["quoteToken"]!.GetValue<string>();
        var key = NewIdempotencyKey();

        // The commit succeeds, but the client discards the response (network loss).
        var lost = await customer.PlaceOrderAsync(token, key, items);
        Assert.Equal(HttpStatusCode.Created, lost.StatusCode);
        var original = (await ApiSession.ReadJsonAsync(lost))["order"]!;
        var orderId = original["id"]!.GetValue<string>();
        Assert.Equal(250m, (decimal)original["total"]!);

        await BreakTheWorldAsync(admin, product);
        var ordersBefore = await OrderCountAsync();
        var ledgerBefore = await LedgerHighWaterAsync(product.VariantId);

        var retry = await customer.PlaceOrderAsync(token, key, items);

        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var retryBody = await ApiSession.ReadJsonAsync(retry);
        Assert.True(retryBody["isDuplicate"]!.GetValue<bool>());
        Assert.Equal(orderId, retryBody["order"]!["id"]!.GetValue<string>());
        Assert.Equal(original.ToJsonString(), retryBody["order"]!.ToJsonString());
        Assert.Equal(250m, (decimal)retryBody["order"]!["total"]!);
        Assert.Equal(0, await StockOfAsync(product.VariantId));
        Assert.Equal(ordersBefore, await OrderCountAsync());
        Assert.Equal(ledgerBefore, await LedgerHighWaterAsync(product.VariantId));

        // The recovery endpoint hands back that very order.
        var recovered = await customer.Client.GetAsync($"/api/v1/checkout/attempts/{key}");
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        var recoveredBody = await ApiSession.ReadJsonAsync(recovered);
        Assert.True(recoveredBody["isDuplicate"]!.GetValue<bool>());
        Assert.Equal(orderId, recoveredBody["order"]!["id"]!.GetValue<string>());
        Assert.Equal(original.ToJsonString(), recoveredBody["order"]!.ToJsonString());

        // Control: the world really is broken for a NEW attempt, so the replay above was not vacuous.
        var fresh = await customer.PlaceOrderAsync(token, NewIdempotencyKey(), items);
        Assert.Equal(HttpStatusCode.Conflict, fresh.StatusCode);
        Assert.Equal("QuoteChanged", await ErrorCodeOfAsync(fresh));
        Assert.Equal(ordersBefore, await OrderCountAsync());
    }

    [Fact]
    public async Task Guest_retry_with_the_guest_cookie_returns_the_same_order_after_stock_and_price_changed()
    {
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);
        var product = await CreateProductAsync(admin, price: 200m, stock: 3);
        var items = new[] { (product.VariantId, 1) };

        var guest = NewSession();
        await guest.CreateGuestSessionAsync();
        var token = (await guest.QuoteAsync(items))["quoteToken"]!.GetValue<string>();
        var key = NewIdempotencyKey();

        var lost = await guest.PlaceOrderAsync(token, key, items);
        Assert.Equal(HttpStatusCode.Created, lost.StatusCode);
        var original = (await ApiSession.ReadJsonAsync(lost))["order"]!;
        var orderId = original["id"]!.GetValue<string>();
        Assert.Null(original["customerId"]);

        await BreakTheWorldAsync(admin, product);
        var ordersBefore = await OrderCountAsync();

        var retry = await guest.PlaceOrderAsync(token, key, items);

        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var retryBody = await ApiSession.ReadJsonAsync(retry);
        Assert.True(retryBody["isDuplicate"]!.GetValue<bool>());
        Assert.Equal(orderId, retryBody["order"]!["id"]!.GetValue<string>());
        Assert.Equal(original.ToJsonString(), retryBody["order"]!.ToJsonString());
        Assert.Equal(0, await StockOfAsync(product.VariantId));
        Assert.Equal(ordersBefore, await OrderCountAsync());

        var recovered = await guest.Client.GetAsync($"/api/v1/checkout/attempts/{key}");
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        Assert.Equal(orderId, (await ApiSession.ReadJsonAsync(recovered))["order"]!["id"]!.GetValue<string>());

        var read = await guest.Client.GetAsync($"/api/v1/orders/{orderId}");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
    }

    [Fact]
    public async Task Attempt_lookup_before_any_commit_is_not_found()
    {
        var (customer, _) = await NewLoggedInSessionAsync();

        var response = await customer.Client.GetAsync($"/api/v1/checkout/attempts/{NewIdempotencyKey()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("NotFound", await ErrorCodeOfAsync(response));
    }

    [Fact]
    public async Task Another_scope_cannot_recover_or_replay_a_checkout_attempt()
    {
        var items = new[] { ("var-1-1", 1) };
        var guestOwner = NewSession();
        await guestOwner.CreateGuestSessionAsync();
        var guestToken = (await guestOwner.QuoteAsync(items))["quoteToken"]!.GetValue<string>();
        var guestKey = NewIdempotencyKey();
        var guestPlaced = await guestOwner.PlaceOrderAsync(guestToken, guestKey, items);
        Assert.Equal(HttpStatusCode.Created, guestPlaced.StatusCode);
        var guestOrderId = (await ApiSession.ReadJsonAsync(guestPlaced))["order"]!["id"]!.GetValue<string>();

        var (customerOwner, _) = await NewLoggedInSessionAsync();
        var customerToken = (await customerOwner.QuoteAsync(items))["quoteToken"]!.GetValue<string>();
        var customerKey = NewIdempotencyKey();
        var customerPlaced = await customerOwner.PlaceOrderAsync(customerToken, customerKey, items);
        Assert.Equal(HttpStatusCode.Created, customerPlaced.StatusCode);
        var customerOrderId = (await ApiSession.ReadJsonAsync(customerPlaced))["order"]!["id"]!.GetValue<string>();

        var otherGuest = NewSession();
        await otherGuest.CreateGuestSessionAsync();
        var (otherCustomer, _) = await NewLoggedInSessionAsync();

        foreach (var (stranger, key) in new[]
        {
            (otherGuest, guestKey), (otherGuest, customerKey),
            (otherCustomer, guestKey), (otherCustomer, customerKey)
        })
        {
            var lookup = await stranger.Client.GetAsync($"/api/v1/checkout/attempts/{key}");
            Assert.Equal(HttpStatusCode.NotFound, lookup.StatusCode);
            var problem = await ApiSession.ReadJsonAsync(lookup);
            Assert.Equal("NotFound", problem["errorCode"]!.GetValue<string>());
            Assert.Null(problem["order"]);
        }

        // Replaying someone else's key with the same cart creates an independent attempt in the stranger's own
        // scope; it can never surface the owner's order.
        var strangerToken = (await otherCustomer.QuoteAsync(items))["quoteToken"]!.GetValue<string>();
        var strangerReplay = await otherCustomer.PlaceOrderAsync(strangerToken, customerKey, items);
        Assert.Equal(HttpStatusCode.Created, strangerReplay.StatusCode);
        var strangerOrder = (await ApiSession.ReadJsonAsync(strangerReplay))["order"]!;
        Assert.NotEqual(customerOrderId, strangerOrder["id"]!.GetValue<string>());
        Assert.NotEqual(guestOrderId, strangerOrder["id"]!.GetValue<string>());

        var ownerRecovery = await customerOwner.Client.GetAsync($"/api/v1/checkout/attempts/{customerKey}");
        Assert.Equal(
            customerOrderId,
            (await ApiSession.ReadJsonAsync(ownerRecovery))["order"]!["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task Visitor_without_login_or_guest_cookie_cannot_recover_a_checkout_attempt()
    {
        var (customer, _) = await NewLoggedInSessionAsync();
        var items = new[] { ("var-1-1", 1) };
        var token = (await customer.QuoteAsync(items))["quoteToken"]!.GetValue<string>();
        var key = NewIdempotencyKey();
        Assert.Equal(HttpStatusCode.Created, (await customer.PlaceOrderAsync(token, key, items)).StatusCode);

        var visitor = NewSession();
        var response = await visitor.Client.GetAsync($"/api/v1/checkout/attempts/{key}");

        // D-GUEST-3: a visitor owns no scope, so the attempt is simply not found; the order is never returned.
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var problem = await ApiSession.ReadJsonAsync(response);
        Assert.Null(problem["order"]);
        Assert.Equal("NotFound", problem["errorCode"]!.GetValue<string>());
    }
}
