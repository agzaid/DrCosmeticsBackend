using System.Globalization;
using System.Net;
using LumaBeauty.Infrastructure.Maintenance;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// D-IDEM-7 and D-GUEST-4: operational records are purged on a schedule, guest access lasts 30 days from the
/// moment an order is placed, and business records are never touched.
/// </summary>
public sealed class RetentionTests : ApiTestBase
{
    public RetentionTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private Task InsertIdempotencyAsync(
        string key, string status, string? orderId, double createdDaysAgo, double? completedDaysAgo) =>
        ExecuteSqlAsync(
            """
            INSERT INTO CheckoutIdempotency (Id, Scope, [Key], Fingerprint, Status, OrderId, CreatedAtUtc, CompletedAtUtc)
            VALUES (@id, 'customer:retention-test', @key, 'fp', @status, @orderId,
                    DATEADD(second, -CAST(@created AS int), SYSUTCDATETIME()),
                    CASE WHEN @completed IS NULL THEN NULL
                         ELSE DATEADD(second, -CAST(@completed AS int), SYSUTCDATETIME()) END)
            """,
            ("@id", $"idem-{Guid.NewGuid():N}"),
            ("@key", key),
            ("@status", status),
            ("@orderId", (object?)orderId ?? DBNull.Value),
            ("@created", (int)(createdDaysAgo * 86400)),
            ("@completed", completedDaysAgo is null ? DBNull.Value : (int)(completedDaysAgo.Value * 86400)));

    private Task InsertGuestSessionAsync(string id, double expiresInDays, double? revokedDaysAgo = null) =>
        ExecuteSqlAsync(
            """
            INSERT INTO GuestSessions (Id, SecretHash, CreatedAtUtc, ExpiresAtUtc, RevokedAtUtc)
            VALUES (@id, @hash, DATEADD(day, -40, SYSUTCDATETIME()),
                    DATEADD(second, CAST(@expires AS int), SYSUTCDATETIME()),
                    CASE WHEN @revoked IS NULL THEN NULL
                         ELSE DATEADD(second, -CAST(@revoked AS int), SYSUTCDATETIME()) END)
            """,
            ("@id", id),
            ("@hash", Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N")),
            ("@expires", (int)(expiresInDays * 86400)),
            ("@revoked", revokedDaysAgo is null ? DBNull.Value : (int)(revokedDaysAgo.Value * 86400)));

    [Fact]
    public async Task Purge_removes_only_records_past_their_retention_and_never_business_records()
    {
        var orderId = await ScalarAsync<string>("SELECT TOP 1 Id FROM Orders ORDER BY Id");

        await InsertIdempotencyAsync("completed-31-days-ago", "Completed", orderId, 31, 31);
        await InsertIdempotencyAsync("completed-29-days-ago", "Completed", orderId, 29, 29);
        await InsertIdempotencyAsync("reserved-2-days-ago", "Reserved", null, 2, null);
        await InsertIdempotencyAsync("reserved-just-now", "Reserved", null, 0, null);

        await InsertGuestSessionAsync("gs-expired-8-days-ago", expiresInDays: -8);
        await InsertGuestSessionAsync("gs-expired-6-days-ago", expiresInDays: -6);
        await InsertGuestSessionAsync("gs-active", expiresInDays: 20);
        await InsertGuestSessionAsync("gs-revoked-8-days-ago", expiresInDays: 20, revokedDaysAgo: 8);
        await InsertGuestSessionAsync("gs-revoked-2-days-ago", expiresInDays: 20, revokedDaysAgo: 2);

        var ordersBefore = await OrderCountAsync();
        var redemptionsBefore = await ScalarAsync<int>("SELECT COUNT(*) FROM DiscountRedemptions");
        var auditBefore = await ScalarAsync<int>("SELECT COUNT(*) FROM InventoryAdjustments");
        var historyBefore = await ScalarAsync<int>("SELECT COUNT(*) FROM OrderStatusHistory");

        RetentionResult result;
        using (var scope = Fixture.Services.CreateScope())
        {
            result = await scope.ServiceProvider.GetRequiredService<RetentionPurger>().PurgeAsync(DateTime.UtcNow);
        }

        Assert.Equal(new RetentionResult(1, 1, 2), result);

        var remainingKeys = await ScalarAsync<string>(
            "SELECT STRING_AGG([Key], ',') WITHIN GROUP (ORDER BY [Key]) FROM CheckoutIdempotency WHERE Scope = 'customer:retention-test'");
        Assert.Equal("completed-29-days-ago,reserved-just-now", remainingKeys);

        var remainingSessions = await ScalarAsync<string>(
            "SELECT STRING_AGG(Id, ',') WITHIN GROUP (ORDER BY Id) FROM GuestSessions WHERE Id LIKE 'gs-%'");
        Assert.Equal("gs-active,gs-expired-6-days-ago,gs-revoked-2-days-ago", remainingSessions);

        Assert.Equal(ordersBefore, await OrderCountAsync());
        Assert.Equal(redemptionsBefore, await ScalarAsync<int>("SELECT COUNT(*) FROM DiscountRedemptions"));
        Assert.Equal(auditBefore, await ScalarAsync<int>("SELECT COUNT(*) FROM InventoryAdjustments"));
        Assert.Equal(historyBefore, await ScalarAsync<int>("SELECT COUNT(*) FROM OrderStatusHistory"));
    }

    [Fact]
    public async Task Purge_drains_a_backlog_larger_than_one_batch()
    {
        for (var i = 0; i < 5; i++)
        {
            await InsertIdempotencyAsync($"backlog-{i}", "Completed", null, 40, 40);
        }

        int purged;
        using (var scope = Fixture.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var purger = new RetentionPurger(db, new RetentionOptions(BatchSize: 2));
            purged = (await purger.PurgeAsync(DateTime.UtcNow)).IdempotencyRecords;
        }

        Assert.True(purged >= 5);
        Assert.Equal(
            0,
            await ScalarAsync<int>("SELECT COUNT(*) FROM CheckoutIdempotency WHERE [Key] LIKE 'backlog-%'"));
    }

    [Fact]
    public async Task Guest_access_lasts_thirty_days_from_placement_even_when_the_session_is_nearly_expired()
    {
        var guest = NewSession();
        var sessionId = await guest.CreateGuestSessionAsync();
        var originalCookie = guest.SetCookieValues.Single(value => value.StartsWith("luma_guest=", StringComparison.Ordinal));
        var secret = originalCookie.Split(';')[0]["luma_guest=".Length..];

        // An old browser session with one day of validity left.
        await ExecuteSqlAsync(
            "UPDATE GuestSessions SET ExpiresAtUtc = DATEADD(day, 1, SYSUTCDATETIME()) WHERE Id = @id",
            ("@id", sessionId));

        var items = new[] { ("var-1-2", 1) };
        var quote = await guest.QuoteAsync(items);
        var response = await guest.PlaceOrderAsync(
            quote["quoteToken"]!.GetValue<string>(), NewIdempotencyKey(), items);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var expiresAt = await ScalarAsync<DateTime>(
            "SELECT ExpiresAtUtc FROM GuestSessions WHERE Id = @id", ("@id", sessionId));
        Assert.InRange(
            expiresAt,
            DateTime.UtcNow.AddDays(30).AddMinutes(-5),
            DateTime.UtcNow.AddDays(30).AddMinutes(5));

        // The browser is handed the same credential with the extended expiry.
        var reissued = response.Headers.GetValues("Set-Cookie")
            .Single(value => value.StartsWith("luma_guest=", StringComparison.Ordinal));
        Assert.Equal(secret, reissued.Split(';')[0]["luma_guest=".Length..]);

        var expiresAttribute = reissued.Split(';')
            .Select(part => part.Trim())
            .Single(part => part.StartsWith("expires=", StringComparison.OrdinalIgnoreCase))["expires=".Length..];
        var cookieExpiry = DateTimeOffset.Parse(expiresAttribute, CultureInfo.InvariantCulture).UtcDateTime;
        Assert.InRange(
            cookieExpiry,
            DateTime.UtcNow.AddDays(30).AddMinutes(-5),
            DateTime.UtcNow.AddDays(30).AddMinutes(5));
    }
}
