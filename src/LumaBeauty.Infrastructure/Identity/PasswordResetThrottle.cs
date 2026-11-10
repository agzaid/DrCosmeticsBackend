namespace LumaBeauty.Infrastructure.Identity;

/// <summary>
/// At most one reset email per account per <see cref="Cooldown"/>. Without it, anyone could type a stranger's address
/// in a loop and fill that person's inbox or use up the mailbox's daily sending limit; the per-address rate limit
/// alone allows that. A request inside the window is ignored without a word, so the reply stays the same.
/// The window is kept in memory: a restart, or a second server, starts it afresh.
/// </summary>
public sealed class PasswordResetThrottle
{
    public static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(60);

    private const int PruneAbove = 1024;

    private readonly Dictionary<string, DateTime> _lastGranted = new(StringComparer.Ordinal);

    /// <summary>True, and the window starts, unless the account was granted one within the last <see cref="Cooldown"/>.</summary>
    public bool TryAcquire(string accountId, DateTime utcNow)
    {
        lock (_lastGranted)
        {
            if (_lastGranted.TryGetValue(accountId, out var previous) && utcNow - previous < Cooldown)
            {
                return false;
            }

            if (_lastGranted.Count >= PruneAbove)
            {
                foreach (var expired in _lastGranted.Where(entry => utcNow - entry.Value >= Cooldown).Select(entry => entry.Key).ToList())
                {
                    _lastGranted.Remove(expired);
                }
            }

            _lastGranted[accountId] = utcNow;
            return true;
        }
    }
}
