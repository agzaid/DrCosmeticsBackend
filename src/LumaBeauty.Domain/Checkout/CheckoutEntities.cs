namespace LumaBeauty.Domain.Checkout;

public enum IdempotencyStatus
{
    Reserved,
    Completed
}

/// <summary>
/// Durable idempotency record. Unique on (Scope, Key) with binary collation so that case or accent
/// differences never merge two distinct keys.
/// </summary>
public sealed class CheckoutIdempotency
{
    public string Id { get; set; } = string.Empty;
    public string Scope { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
    public string Fingerprint { get; set; } = string.Empty;
    public IdempotencyStatus Status { get; set; } = IdempotencyStatus.Reserved;
    public string? OrderId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
}

/// <summary>
/// Guest checkout scope. Only the SHA-256 hash of the cookie secret is stored; the raw credential
/// never touches the database or logs.
/// </summary>
public sealed class GuestSession
{
    public string Id { get; set; } = string.Empty;
    public string SecretHash { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
    public DateTime? RevokedAtUtc { get; set; }

    public bool IsActive(DateTime nowUtc) => RevokedAtUtc is null && nowUtc < ExpiresAtUtc;
}
