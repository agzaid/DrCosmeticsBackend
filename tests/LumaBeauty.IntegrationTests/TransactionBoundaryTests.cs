using System.Net;
using LumaBeauty.IntegrationTests.Infrastructure;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// Failure behaviour of the checkout and administration transaction boundary, proven on real SQL Server by
/// injecting faults into the actual EF pipeline: mid-transaction crash, failure before COMMIT, lost COMMIT
/// acknowledgement (transient and not), duplicate in-flight submissions and bounded waiting.
/// </summary>
public sealed class TransactionBoundaryTests : ApiTestBase
{
    private const string Variant = "var-1-2";
    private const string Coupon = "WELCOME15";

    public TransactionBoundaryTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    /// <summary>Every durable side effect a checkout can leave behind.</summary>
    private sealed record SideEffects(
        int Stock, int Orders, int CouponUsage, int Redemptions, int AuditRows, int Reservations);

    private async Task<SideEffects> SnapshotAsync() => new(
        await StockOfAsync(Variant),
        await OrderCountAsync(),
        await CouponUsageAsync(Coupon),
        await ScalarAsync<int>("SELECT COUNT(*) FROM DiscountRedemptions"),
        await ScalarAsync<int>("SELECT COUNT(*) FROM InventoryAdjustments"),
        await ScalarAsync<int>("SELECT COUNT(*) FROM CheckoutIdempotency"));

    private async Task<(ApiSession Buyer, string Token, (string, int)[] Items)> ArrangeAsync(int quantity = 2)
    {
        Fixture.Faults.Reset();
        await SetStockAsync(Variant, 20);
        var items = new[] { (Variant, quantity) };
        var (buyer, token) = await QuotedBuyerAsync(items, Coupon);
        return (buyer, token, items);
    }

    private static void AssertCheckoutCommittedOnce(SideEffects before, SideEffects after, int quantity)
    {
        Assert.Equal(before.Stock - quantity, after.Stock);
        Assert.Equal(before.Orders + 1, after.Orders);
        Assert.Equal(before.CouponUsage + 1, after.CouponUsage);
        Assert.Equal(before.Redemptions + 1, after.Redemptions);
        Assert.Equal(before.AuditRows + 1, after.AuditRows);
        Assert.Equal(before.Reservations + 1, after.Reservations);
    }

    [Fact]
    public async Task Exception_after_stock_deduction_rolls_back_every_side_effect_and_the_key_stays_usable()
    {
        var (buyer, token, items) = await ArrangeAsync();
        var key = NewIdempotencyKey();
        var before = await SnapshotAsync();

        var rule = Fixture.Faults.Arm(
            FaultPhase.CommandExecuting,
            () => new InvalidOperationException("simulated crash after the stock deduction"),
            operation: "place",
            commandContains: "INSERT INTO [Orders]");

        var failed = await buyer.PlaceOrderAsync(token, key, items, Coupon, testOperation: "place");

        Assert.Equal(1, rule.Fired);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.DoesNotContain("simulated crash", await failed.Content.ReadAsStringAsync());
        Assert.Equal(before, await SnapshotAsync());

        var retried = await buyer.PlaceOrderAsync(token, key, items, Coupon, testOperation: "place");

        Assert.Equal(HttpStatusCode.Created, retried.StatusCode);
        AssertCheckoutCommittedOnce(before, await SnapshotAsync(), 2);
    }

    [Fact]
    public async Task Non_transient_failure_before_commit_rolls_back_and_releases_the_key()
    {
        var (buyer, token, items) = await ArrangeAsync();
        var key = NewIdempotencyKey();
        var before = await SnapshotAsync();

        var rule = Fixture.Faults.Arm(
            FaultPhase.BeforeCommit,
            () => new InvalidOperationException("simulated failure just before COMMIT"),
            operation: "place");

        var failed = await buyer.PlaceOrderAsync(token, key, items, Coupon, testOperation: "place");

        Assert.Equal(1, rule.Fired);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.Equal(before, await SnapshotAsync());

        var retried = await buyer.PlaceOrderAsync(token, key, items, Coupon, testOperation: "place");

        Assert.Equal(HttpStatusCode.Created, retried.StatusCode);
        AssertCheckoutCommittedOnce(before, await SnapshotAsync(), 2);
    }

    [Fact]
    public async Task Transient_failure_before_commit_is_retried_as_a_whole_and_creates_one_order()
    {
        var (buyer, token, items) = await ArrangeAsync();
        var key = NewIdempotencyKey();
        var before = await SnapshotAsync();

        var rule = Fixture.Faults.Arm(
            FaultPhase.BeforeCommit,
            () => new TimeoutException("simulated transient failure before COMMIT"),
            operation: "place");

        var response = await buyer.PlaceOrderAsync(token, key, items, Coupon, testOperation: "place");

        Assert.Equal(1, rule.Fired);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        AssertCheckoutCommittedOnce(before, await SnapshotAsync(), 2);
    }

    [Fact]
    public async Task Lost_commit_acknowledgement_is_verified_instead_of_executing_the_checkout_twice()
    {
        var (buyer, token, items) = await ArrangeAsync();
        var key = NewIdempotencyKey();
        var before = await SnapshotAsync();

        var rule = Fixture.Faults.Arm(
            FaultPhase.AfterCommit,
            () => new TimeoutException("simulated lost COMMIT acknowledgement"),
            operation: "place");

        var response = await buyer.PlaceOrderAsync(token, key, items, Coupon, testOperation: "place");

        Assert.Equal(1, rule.Fired);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var body = await ApiSession.ReadJsonAsync(response);
        var orderId = body["order"]!["id"]!.GetValue<string>();
        AssertCheckoutCommittedOnce(before, await SnapshotAsync(), 2);
        Assert.Equal(
            orderId,
            await ScalarAsync<string>(
                "SELECT OrderId FROM CheckoutIdempotency WHERE [Key] = @key AND Status = 'Completed'", ("@key", key)));
    }

    [Fact]
    public async Task Non_transient_failure_after_commit_still_reports_the_committed_order()
    {
        var (buyer, token, items) = await ArrangeAsync();
        var key = NewIdempotencyKey();
        var before = await SnapshotAsync();

        var rule = Fixture.Faults.Arm(
            FaultPhase.AfterCommit,
            () => new InvalidOperationException("simulated failure after COMMIT"),
            operation: "place");

        var response = await buyer.PlaceOrderAsync(token, key, items, Coupon, testOperation: "place");

        Assert.Equal(1, rule.Fired);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        AssertCheckoutCommittedOnce(before, await SnapshotAsync(), 2);
    }

    [Fact]
    public async Task Admin_stock_delta_is_applied_once_when_the_commit_acknowledgement_is_lost()
    {
        Fixture.Faults.Reset();
        await SetStockAsync(Variant, 20);
        var (admin, _) = await NewLoggedInSessionAsync(admin: true);
        var mark = await LedgerHighWaterAsync(Variant);

        var rule = Fixture.Faults.Arm(
            FaultPhase.AfterCommit,
            () => new TimeoutException("simulated lost COMMIT acknowledgement"),
            operation: "adjust");

        var response = await AdminAdjustStockAsync(admin, Variant, delta: 5, testOperation: "adjust");

        Assert.Equal(1, rule.Fired);

        // The outcome is genuinely unknown to the server, so it must say so rather than guess, and it must
        // never re-run a relative adjustment that already committed.
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await ApiSession.ReadJsonAsync(response);
        Assert.Equal("OutcomeUnknown", body["errorCode"]!.GetValue<string>());

        Assert.Equal(25, await StockOfAsync(Variant));
        var rows = await LedgerSinceAsync(Variant, mark);
        Assert.Single(rows);
        AssertLedgerChain(rows, 20, 25);
    }

    [Fact]
    public async Task Concurrent_duplicate_submissions_return_the_same_order_after_a_bounded_wait()
    {
        var (buyer, token, items) = await ArrangeAsync();
        var key = NewIdempotencyKey();
        var before = await SnapshotAsync();

        await using var gate = await RowLockGate.HoldVariantAsync(Fixture.ApplicationConnectionString, Variant);

        var first = buyer.PlaceOrderAsync(token, key, items, Coupon, testOperation: "first");
        await gate.WaitForBlockedAsync(1);

        var second = buyer.PlaceOrderAsync(token, key, items, Coupon, testOperation: "second");
        await Fixture.Faults.WaitForCommandAsync("second", "CheckoutIdempotency");

        await gate.ReleaseAsync();
        var responses = await Task.WhenAll(first, second);

        Assert.Equal(HttpStatusCode.Created, responses[0].StatusCode);
        Assert.Equal(HttpStatusCode.OK, responses[1].StatusCode);

        var firstBody = await ApiSession.ReadJsonAsync(responses[0]);
        var secondBody = await ApiSession.ReadJsonAsync(responses[1]);
        Assert.False(firstBody["isDuplicate"]!.GetValue<bool>());
        Assert.True(secondBody["isDuplicate"]!.GetValue<bool>());
        Assert.Equal(
            firstBody["order"]!["id"]!.GetValue<string>(),
            secondBody["order"]!["id"]!.GetValue<string>());

        AssertCheckoutCommittedOnce(before, await SnapshotAsync(), 2);
    }

    [Fact]
    public async Task A_duplicate_that_outwaits_an_in_flight_attempt_proceeds_when_that_attempt_fails()
    {
        var (buyer, token, items) = await ArrangeAsync();
        var key = NewIdempotencyKey();
        var before = await SnapshotAsync();

        var rule = Fixture.Faults.Arm(
            FaultPhase.CommandExecuting,
            () => new InvalidOperationException("simulated crash of the first attempt"),
            operation: "first",
            commandContains: "INSERT INTO [Orders]");

        await using var gate = await RowLockGate.HoldVariantAsync(Fixture.ApplicationConnectionString, Variant);

        var first = buyer.PlaceOrderAsync(token, key, items, Coupon, testOperation: "first");
        await gate.WaitForBlockedAsync(1);

        var second = buyer.PlaceOrderAsync(token, key, items, Coupon, testOperation: "second");
        await Fixture.Faults.WaitForCommandAsync("second", "CheckoutIdempotency");

        await gate.ReleaseAsync();
        var responses = await Task.WhenAll(first, second);

        Assert.Equal(1, rule.Fired);
        Assert.Equal(HttpStatusCode.InternalServerError, responses[0].StatusCode);
        Assert.Equal(HttpStatusCode.Created, responses[1].StatusCode);
        AssertCheckoutCommittedOnce(before, await SnapshotAsync(), 2);
    }

    [Fact]
    public async Task A_connection_severed_mid_checkout_leaves_nothing_behind_and_the_key_stays_usable()
    {
        var (buyer, token, items) = await ArrangeAsync();
        var key = NewIdempotencyKey();
        var before = await SnapshotAsync();

        await using var gate = await RowLockGate.HoldVariantAsync(Fixture.ApplicationConnectionString, Variant);

        // The checkout has reserved its key and is queued on the stock update: its transaction is open.
        var first = buyer.PlaceOrderAsync(token, key, items, Coupon, testOperation: "first");
        await gate.WaitForBlockedAsync(1);
        var severed = (await gate.BlockedConnectionsAsync()).Single();

        // A real connection fault, not an injected exception: the server aborts the session and its transaction.
        await gate.KillAsync(severed);
        var failed = await first;

        // The client sees an error (the server reports error 596, which is not a retryable condition), never a
        // half-finished order, and the reservation, stock, coupon and audit rows all went with the transaction.
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.Equal("InternalError", (await ApiSession.ReadJsonAsync(failed))["errorCode"]!.GetValue<string>());
        Assert.False(await gate.ConnectionExistsAsync(severed.ConnectionId));
        Assert.Equal(before, await SnapshotAsync());

        // The same key is not stuck "in progress": retrying it creates exactly one order.
        await gate.ReleaseAsync();
        var retry = await buyer.PlaceOrderAsync(token, key, items, Coupon, testOperation: "retry");
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        AssertCheckoutCommittedOnce(before, await SnapshotAsync(), 2);

        var replay = await buyer.PlaceOrderAsync(token, key, items, Coupon, testOperation: "replay");
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        AssertCheckoutCommittedOnce(before, await SnapshotAsync(), 2);
    }

    [Fact]
    public async Task Waiting_for_an_in_flight_attempt_is_bounded()
    {
        var (buyer, token, items) = await ArrangeAsync();
        var key = NewIdempotencyKey();

        await using var gate = await RowLockGate.HoldVariantAsync(Fixture.ApplicationConnectionString, Variant);

        var first = buyer.PlaceOrderAsync(token, key, items, Coupon, testOperation: "first");
        await gate.WaitForBlockedAsync(1);

        var started = System.Diagnostics.Stopwatch.StartNew();
        var waited = await buyer.PlaceOrderAsync(token, key, items, Coupon, testOperation: "second");
        started.Stop();

        Assert.Equal(HttpStatusCode.Conflict, waited.StatusCode);
        var body = await ApiSession.ReadJsonAsync(waited);
        Assert.Equal("CheckoutInProgress", body["errorCode"]!.GetValue<string>());
        Assert.True(waited.Headers.TryGetValues("Retry-After", out var retryAfter) && retryAfter.Any());

        // It really waited (configured lock timeout is one second in tests) and it did not wait forever.
        Assert.InRange(started.Elapsed, TimeSpan.FromMilliseconds(900), TimeSpan.FromSeconds(8));

        await gate.ReleaseAsync();
        Assert.Equal(HttpStatusCode.Created, (await first).StatusCode);

        var replay = await buyer.PlaceOrderAsync(token, key, items, Coupon, testOperation: "third");
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
    }
}
