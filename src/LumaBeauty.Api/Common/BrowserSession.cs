using LumaBeauty.Api.Security;
using LumaBeauty.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;

namespace LumaBeauty.Api.Common;

/// <summary>
/// The sign-in token's lifecycle. The JSON API and the administration pages share one token cookie, so both start
/// and end a session through this class and the two can never disagree about what signing out means.
/// </summary>
public sealed class BrowserSession
{
    /// <summary>How long a token lives. A "remember me" cookie lasts as long; otherwise it ends with the browser.</summary>
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    private readonly UserManager<ApplicationUser> _users;
    private readonly SessionTokens _tokens;
    private readonly IHttpContextAccessor _accessor;
    private readonly IHostEnvironment _environment;

    public BrowserSession(
        UserManager<ApplicationUser> users,
        SessionTokens tokens,
        IHttpContextAccessor accessor,
        IHostEnvironment environment)
    {
        _users = users;
        _tokens = tokens;
        _accessor = accessor;
        _environment = environment;
    }

    public async Task SignInAsync(string userId, bool persistent)
    {
        var user = await _users.FindByIdAsync(userId);
        if (user is null)
        {
            return;
        }

        var expires = DateTime.UtcNow.Add(Lifetime);
        var token = _tokens.Create(user, await _users.GetRolesAsync(user), expires);
        var options = CookieOptions();
        if (persistent)
        {
            options.Expires = new DateTimeOffset(expires);
        }

        Response.Cookies.Append(SessionTokens.CookieName, token, options);
    }

    /// <summary>
    /// Clearing the browser cookie is not enough: a token is self-contained, so a copy of it would keep working until
    /// it expires. Rotating the security stamp makes every issued token for this account fail validation immediately
    /// (it signs the account out on every device).
    /// </summary>
    public async Task SignOutAsync(string? userId)
    {
        var user = userId is null ? null : await _users.FindByIdAsync(userId);
        if (user is not null)
        {
            await _users.UpdateSecurityStampAsync(user);
        }

        Response.Cookies.Delete(SessionTokens.CookieName, CookieOptions());
    }

    private HttpResponse Response =>
        (_accessor.HttpContext ?? throw new InvalidOperationException("There is no current request.")).Response;

    private CookieOptions CookieOptions() => new()
    {
        HttpOnly = true,
        Secure = !_environment.IsDevelopment(),
        SameSite = SameSiteMode.Lax,
        Path = "/",
        IsEssential = true
    };
}
