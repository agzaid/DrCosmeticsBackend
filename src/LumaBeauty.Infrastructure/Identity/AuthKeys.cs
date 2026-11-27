using System.Security.Cryptography;
using System.Text;

namespace LumaBeauty.Infrastructure.Identity;

/// <summary>
/// The one configured secret (<c>Jwt:SigningKey</c>) behind every token the application signs itself: the sign-in
/// JWT, the anti-forgery token, the flash-notice cookie and the password-reset token. Each purpose gets its own
/// derived key, so a value signed for one purpose is never accepted for another. Nothing here is written to disk, so
/// no key folder or key table has to survive a deployment; the secret in configuration is the whole state.
/// </summary>
public sealed class AuthKeys
{
    public const int MinimumLength = 32;

    private readonly byte[] _master;

    public AuthKeys(string secret)
    {
        if (string.IsNullOrWhiteSpace(secret) || secret.Length < MinimumLength)
        {
            throw new ArgumentException(
                $"Jwt:SigningKey must be at least {MinimumLength} characters (use 64 random hex characters).",
                nameof(secret));
        }

        _master = Encoding.UTF8.GetBytes(secret);
    }

    /// <summary>A 32-byte key that belongs to <paramref name="purpose"/> alone.</summary>
    public byte[] Derive(string purpose) =>
        HMACSHA256.HashData(_master, Encoding.UTF8.GetBytes("LumaBeauty/" + purpose));

    /// <summary>The signature of <paramref name="payload"/> under the key of <paramref name="purpose"/>.</summary>
    public byte[] Sign(string purpose, ReadOnlySpan<byte> payload) =>
        HMACSHA256.HashData(Derive(purpose), payload);
}
