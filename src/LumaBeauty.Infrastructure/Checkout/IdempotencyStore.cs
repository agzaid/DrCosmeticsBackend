using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Checkout;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.Checkout;

/// <param name="ReservationTimeoutSeconds">Age after which an abandoned reservation may be taken over.</param>
/// <param name="LockTimeoutSeconds">
/// Longest a duplicate request waits for the attempt that holds its key (D-IDEM-5). Zero disables waiting.
/// </param>
public sealed record IdempotencyOptions(int ReservationTimeoutSeconds = 120, int LockTimeoutSeconds = 10);

public sealed class IdempotencyStore : IIdempotencyStore
{
    private readonly ApplicationDbContext _db;
    private readonly IClock _clock;
    private readonly IdempotencyOptions _options;

    public IdempotencyStore(ApplicationDbContext db, IClock clock, IdempotencyOptions options)
    {
        _db = db;
        _clock = clock;
        _options = options;
    }

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// Reserves the key, or resolves the existing reservation. When another attempt still holds the key this
    /// waits (bounded by <see cref="IdempotencyOptions.LockTimeoutSeconds"/>) for it to finish: a completed
    /// attempt is replayed, a failed one releases the key and this request takes it over, and only a wait that
    /// outlasts the bound yields <see cref="IdempotencyOutcomeKind.InProgress"/>.
    /// </summary>
    public async Task<IdempotencyOutcome> ReserveAsync(
        string scope, string key, string fingerprint, CancellationToken cancellationToken = default)
    {
        var waited = Stopwatch.StartNew();
        var lockTimeout = TimeSpan.FromSeconds(_options.LockTimeoutSeconds);

        while (true)
        {
            var outcome = await TryReserveOnceAsync(scope, key, fingerprint, cancellationToken);
            if (outcome.Kind != IdempotencyOutcomeKind.InProgress || waited.Elapsed >= lockTimeout)
            {
                return outcome;
            }

            var remaining = lockTimeout - waited.Elapsed;
            await Task.Delay(remaining < PollInterval ? remaining : PollInterval, cancellationToken);
        }
    }

    private async Task<IdempotencyOutcome> TryReserveOnceAsync(
        string scope, string key, string fingerprint, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        var id = $"idem-{Guid.NewGuid():N}";

        try
        {
            IEnumerable<object> arguments = new object[]
            {
                id, scope, key, fingerprint, nameof(IdempotencyStatus.Reserved), now
            };

            await _db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO CheckoutIdempotency (Id, Scope, [Key], Fingerprint, Status, CreatedAtUtc)
                VALUES ({0}, {1}, {2}, {3}, {4}, {5})
                """,
                arguments,
                cancellationToken);

            return new IdempotencyOutcome(IdempotencyOutcomeKind.Acquired, id, null);
        }
        catch (SqlException exception) when (exception.Number is 2601 or 2627)
        {
            return await ResolveExistingAsync(scope, key, fingerprint, now, cancellationToken);
        }
    }

    private async Task<IdempotencyOutcome> ResolveExistingAsync(
        string scope, string key, string fingerprint, DateTime now, CancellationToken cancellationToken)
    {
        var existing = await _db.CheckoutIdempotency
            .AsNoTracking()
            .FirstOrDefaultAsync(record => record.Scope == scope && record.Key == key, cancellationToken);

        if (existing is null)
        {
            // The conflicting row disappeared (released by a failed attempt): the caller may retry.
            return new IdempotencyOutcome(IdempotencyOutcomeKind.InProgress, null, null);
        }

        if (existing.Status == IdempotencyStatus.Completed)
        {
            return existing.Fingerprint == fingerprint
                ? new IdempotencyOutcome(IdempotencyOutcomeKind.Replay, existing.Id, existing.OrderId)
                : new IdempotencyOutcome(IdempotencyOutcomeKind.PayloadConflict, existing.Id, existing.OrderId);
        }

        var staleBefore = now.AddSeconds(-_options.ReservationTimeoutSeconds);
        if (existing.CreatedAtUtc <= staleBefore)
        {
            IEnumerable<object> arguments = new object[] { fingerprint, now, existing.Id, existing.CreatedAtUtc };
            var taken = await _db.Database.ExecuteSqlRawAsync(
                """
                UPDATE CheckoutIdempotency
                SET Fingerprint = {0}, CreatedAtUtc = {1}
                WHERE Id = {2} AND Status = 'Reserved' AND CreatedAtUtc = {3}
                """,
                arguments,
                cancellationToken);

            if (taken == 1)
            {
                return new IdempotencyOutcome(IdempotencyOutcomeKind.Acquired, existing.Id, null);
            }
        }

        return new IdempotencyOutcome(IdempotencyOutcomeKind.InProgress, existing.Id, null);
    }

    public async Task CompleteAsync(
        string recordId, string orderId, CancellationToken cancellationToken = default)
    {
        var now = _clock.UtcNow;
        var affected = await _db.CheckoutIdempotency
            .Where(record => record.Id == recordId && record.Status == IdempotencyStatus.Reserved)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(record => record.Status, IdempotencyStatus.Completed)
                    .SetProperty(record => record.OrderId, orderId)
                    .SetProperty(record => record.CompletedAtUtc, now),
                cancellationToken);

        if (affected == 0)
        {
            throw new InvalidOperationException(
                $"Idempotency reservation '{recordId}' could not be completed.");
        }
    }

    public Task ReleaseAsync(string recordId, CancellationToken cancellationToken = default) =>
        _db.CheckoutIdempotency
            .Where(record => record.Id == recordId && record.Status == IdempotencyStatus.Reserved)
            .ExecuteDeleteAsync(cancellationToken);

    public Task<string?> FindOrderIdAsync(
        string scope, string key, CancellationToken cancellationToken = default) =>
        _db.CheckoutIdempotency
            .AsNoTracking()
            .Where(record =>
                record.Scope == scope
                && record.Key == key
                && record.Status == IdempotencyStatus.Completed
                && record.OrderId != null)
            .Select(record => record.OrderId)
            .FirstOrDefaultAsync(cancellationToken);
}

public sealed class GuestSessionStore : IGuestSessionStore
{
    private readonly ApplicationDbContext _db;
    private readonly IClock _clock;

    public GuestSessionStore(ApplicationDbContext db, IClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public async Task<GuestSessionTicket> CreateAsync(
        TimeSpan lifetime, CancellationToken cancellationToken = default)
    {
        var secret = Base64Url(RandomNumberGenerator.GetBytes(32));
        var now = _clock.UtcNow;

        var session = new GuestSession
        {
            Id = $"gs-{Guid.NewGuid():N}",
            SecretHash = Hash(secret),
            CreatedAtUtc = now,
            ExpiresAtUtc = now.Add(lifetime)
        };

        _db.GuestSessions.Add(session);
        await _db.SaveChangesAsync(cancellationToken);

        return new GuestSessionTicket(session.Id, secret);
    }

    public async Task<string?> ResolveAsync(string secret, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(secret))
        {
            return null;
        }

        var hash = Hash(secret);
        var now = _clock.UtcNow;

        var session = await _db.GuestSessions
            .AsNoTracking()
            .FirstOrDefaultAsync(
                candidate => candidate.SecretHash == hash
                    && candidate.RevokedAtUtc == null
                    && candidate.ExpiresAtUtc > now,
                cancellationToken);

        return session?.Id;
    }

    public Task RevokeAsync(string secret, CancellationToken cancellationToken = default)
    {
        var hash = Hash(secret);
        var now = _clock.UtcNow;

        return _db.GuestSessions
            .Where(session => session.SecretHash == hash && session.RevokedAtUtc == null)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(session => session.RevokedAtUtc, now),
                cancellationToken);
    }

    public async Task<DateTime?> RenewAsync(
        string sessionId, TimeSpan lifetime, CancellationToken cancellationToken = default)
    {
        var target = _clock.UtcNow.Add(lifetime);

        await _db.GuestSessions
            .Where(session => session.Id == sessionId && session.RevokedAtUtc == null && session.ExpiresAtUtc < target)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(session => session.ExpiresAtUtc, target),
                cancellationToken);

        return await _db.GuestSessions
            .AsNoTracking()
            .Where(session => session.Id == sessionId && session.RevokedAtUtc == null)
            .Select(session => (DateTime?)session.ExpiresAtUtc)
            .FirstOrDefaultAsync(cancellationToken);
    }

    private static string Hash(string secret) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    internal static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
