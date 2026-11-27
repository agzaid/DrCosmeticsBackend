using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using LumaBeauty.Application.Auth;
using LumaBeauty.Application.Common;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;

namespace LumaBeauty.Infrastructure.Identity;

/// <summary>
/// Password-reset tokens signed with the configured secret instead of the data-protection key ring, so a restart,
/// a redeployment or a second server never invalidates a link that was already mailed.
/// <para>
/// A token is its expiry and an HMAC over the purpose, the account id, the account's security stamp and that expiry.
/// Changing the password rotates the stamp, which ends the token (and every sign-in of the account) at once; a
/// refused password changes nothing, so the token stays usable, as <see cref="AccountService"/> documents.
/// </para>
/// </summary>
public sealed class PasswordResetTokenProvider : IUserTwoFactorTokenProvider<ApplicationUser>
{
    public const string Name = "LumaPasswordReset";

    private readonly AuthKeys _keys;
    private readonly PasswordResetSettings _settings;
    private readonly IClock _clock;

    public PasswordResetTokenProvider(AuthKeys keys, PasswordResetSettings settings, IClock clock)
    {
        _keys = keys;
        _settings = settings;
        _clock = clock;
    }

    public async Task<string> GenerateAsync(string purpose, UserManager<ApplicationUser> manager, ApplicationUser user)
    {
        var expires = Now().AddMinutes(_settings.TokenLifetimeMinutes).ToUnixTimeSeconds();
        var signature = await SignAsync(purpose, manager, user, expires);

        Span<byte> expiry = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64BigEndian(expiry, expires);
        return WebEncoders.Base64UrlEncode(expiry) + "." + WebEncoders.Base64UrlEncode(signature);
    }

    public async Task<bool> ValidateAsync(
        string purpose, string token, UserManager<ApplicationUser> manager, ApplicationUser user)
    {
        var parts = token.Split('.');
        if (parts.Length != 2)
        {
            return false;
        }

        byte[] expiry;
        byte[] presented;
        try
        {
            expiry = WebEncoders.Base64UrlDecode(parts[0]);
            presented = WebEncoders.Base64UrlDecode(parts[1]);
        }
        catch (FormatException)
        {
            return false;
        }

        if (expiry.Length != sizeof(long))
        {
            return false;
        }

        var expires = BinaryPrimitives.ReadInt64BigEndian(expiry);
        if (expires < Now().ToUnixTimeSeconds())
        {
            return false;
        }

        var expected = await SignAsync(purpose, manager, user, expires);
        return CryptographicOperations.FixedTimeEquals(expected, presented);
    }

    /// <summary>Reset links are mailed on request; this provider is never offered as a two-factor method.</summary>
    public Task<bool> CanGenerateTwoFactorTokenAsync(UserManager<ApplicationUser> manager, ApplicationUser user) =>
        Task.FromResult(false);

    private DateTimeOffset Now() => new(DateTime.SpecifyKind(_clock.UtcNow, DateTimeKind.Utc));

    private async Task<byte[]> SignAsync(
        string purpose, UserManager<ApplicationUser> manager, ApplicationUser user, long expires)
    {
        var id = await manager.GetUserIdAsync(user);
        var stamp = manager.SupportsUserSecurityStamp ? await manager.GetSecurityStampAsync(user) : string.Empty;
        var payload = Encoding.UTF8.GetBytes($"reset|{purpose}|{id}|{stamp}|{expires}");
        return _keys.Sign("password-reset", payload);
    }
}
