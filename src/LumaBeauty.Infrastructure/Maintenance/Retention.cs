using LumaBeauty.Application.Common;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LumaBeauty.Infrastructure.Maintenance;

/// <summary>
/// Retention policy for operational records (D-IDEM-7, D-GUEST-4). Business records (orders, redemptions,
/// audit rows) are never purged.
/// </summary>
/// <param name="Enabled">Runs the background purge. Disabled in tests, which call the purger directly.</param>
/// <param name="IdempotencyDays">Completed idempotency records are kept this long after completion.</param>
/// <param name="AbandonedReservationDays">
/// Reservations that never completed are purged after this long (a live reservation lasts seconds).
/// </param>
/// <param name="GuestSessionGraceDays">Expired or revoked guest sessions are kept this long, then purged.</param>
/// <param name="IntervalMinutes">Delay between purge cycles.</param>
/// <param name="BatchSize">Rows deleted per statement so a large backlog never holds long locks.</param>
/// <param name="ChatSessionDays">
/// A shopping-assistant session, with the answers, recommendations and events recorded under it, is deleted this long after
/// it started (a visitor can delete theirs at any time before that).
/// </param>
/// <param name="ChatUsageDays">The assistant's per-day usage totals, which hold no personal data, are kept this long.</param>
public sealed record RetentionOptions(
    bool Enabled = true,
    int IdempotencyDays = 30,
    int AbandonedReservationDays = 1,
    int GuestSessionGraceDays = 7,
    int IntervalMinutes = 360,
    int BatchSize = 1000,
    int ChatSessionDays = 90,
    int ChatUsageDays = 400);

public sealed record RetentionResult(int IdempotencyRecords, int AbandonedReservations, int GuestSessions, int ChatSessions = 0);

/// <summary>Deletes operational records past their retention. Idempotent and batch-bounded.</summary>
public sealed class RetentionPurger
{
    private readonly ApplicationDbContext _db;
    private readonly RetentionOptions _options;

    public RetentionPurger(ApplicationDbContext db, RetentionOptions options)
    {
        _db = db;
        _options = options;
    }

    public async Task<RetentionResult> PurgeAsync(DateTime utcNow, CancellationToken cancellationToken = default)
    {
        var completed = await DeleteInBatchesAsync(
            """
            DELETE TOP (@batch) FROM CheckoutIdempotency
            WHERE Status = 'Completed' AND COALESCE(CompletedAtUtc, CreatedAtUtc) < @cutoff
            """,
            utcNow.AddDays(-_options.IdempotencyDays),
            cancellationToken);

        var abandoned = await DeleteInBatchesAsync(
            """
            DELETE TOP (@batch) FROM CheckoutIdempotency
            WHERE Status = 'Reserved' AND CreatedAtUtc < @cutoff
            """,
            utcNow.AddDays(-_options.AbandonedReservationDays),
            cancellationToken);

        var sessions = await DeleteInBatchesAsync(
            """
            DELETE TOP (@batch) FROM GuestSessions
            WHERE ExpiresAtUtc < @cutoff OR (RevokedAtUtc IS NOT NULL AND RevokedAtUtc < @cutoff)
            """,
            utcNow.AddDays(-_options.GuestSessionGraceDays),
            cancellationToken);

        // The children of a chat session (recommendations, events) are removed by the foreign keys' cascade.
        var chatSessions = await DeleteInBatchesAsync(
            """
            DELETE TOP (@batch) FROM [chat].[Sessions]
            WHERE CreatedAtUtc < @cutoff
            """,
            utcNow.AddDays(-_options.ChatSessionDays),
            cancellationToken);

        await DeleteInBatchesAsync(
            """
            DELETE TOP (@batch) FROM [chat].[UsageDaily]
            WHERE [Date] < @cutoff
            """,
            utcNow.AddDays(-_options.ChatUsageDays),
            cancellationToken);

        return new RetentionResult(completed, abandoned, sessions, chatSessions);
    }

    private async Task<int> DeleteInBatchesAsync(
        string sql, DateTime cutoff, CancellationToken cancellationToken)
    {
        var total = 0;
        while (true)
        {
            var deleted = await _db.Database.ExecuteSqlRawAsync(
                sql,
                new object[]
                {
                    new Microsoft.Data.SqlClient.SqlParameter("@batch", _options.BatchSize),
                    new Microsoft.Data.SqlClient.SqlParameter("@cutoff", cutoff)
                },
                cancellationToken);

            total += deleted;
            if (deleted < _options.BatchSize)
            {
                return total;
            }
        }
    }
}

/// <summary>Runs <see cref="RetentionPurger"/> on a timer. A failed cycle is logged and retried next interval.</summary>
public sealed class RetentionService : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly RetentionOptions _options;
    private readonly IClock _clock;
    private readonly ILogger<RetentionService> _logger;

    public RetentionService(
        IServiceScopeFactory scopeFactory,
        RetentionOptions options,
        IClock clock,
        ILogger<RetentionService> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options;
        _clock = clock;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("Retention purge is disabled.");
            return;
        }

        var interval = TimeSpan.FromMinutes(Math.Max(1, _options.IntervalMinutes));

        try
        {
            await Task.Delay(StartupDelay, stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
            {
                await RunCycleAsync(stoppingToken);
                await Task.Delay(interval, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Host is stopping.
        }
    }

    private async Task RunCycleAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var purger = scope.ServiceProvider.GetRequiredService<RetentionPurger>();
            var result = await purger.PurgeAsync(_clock.UtcNow, cancellationToken);

            _logger.LogInformation(
                "Retention purge removed {Completed} completed and {Abandoned} abandoned idempotency records, {Sessions} guest sessions and {ChatSessions} assistant sessions.",
                result.IdempotencyRecords,
                result.AbandonedReservations,
                result.GuestSessions,
                result.ChatSessions);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogError(exception, "Retention purge failed; it will be retried at the next interval.");
        }
    }
}
