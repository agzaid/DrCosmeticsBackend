using LumaBeauty.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;

namespace LumaBeauty.Api.Common;

/// <summary>
/// The authentication cookie's lifecycle. The JSON API and the administration pages share one cookie, so both start
/// and end a session through this class and the two can never disagree about what signing out means.
/// </summary>
public sealed class BrowserSession
{
    private readonly UserManager<ApplicationUser> _users;
    private readonly SignInManager<ApplicationUser> _signInManager;

    public BrowserSession(UserManager<ApplicationUser> users, SignInManager<ApplicationUser> signInManager)
    {
        _users = users;
        _signInManager = signInManager;
    }

    public async Task SignInAsync(string userId, bool persistent)
    {
        var user = await _users.FindByIdAsync(userId);
        if (user is not null)
        {
            await _signInManager.SignInAsync(user, persistent);
        }
    }

    /// <summary>
    /// Clearing the browser cookie is not enough: the cookie ticket is self-contained, so a copy of it would keep
    /// working until it expires. Rotating the security stamp makes every issued ticket for this account fail
    /// validation immediately (it signs the account out on every device).
    /// </summary>
    public async Task SignOutAsync(string? userId)
    {
        var user = userId is null ? null : await _users.FindByIdAsync(userId);
        if (user is not null)
        {
            await _users.UpdateSecurityStampAsync(user);
        }

        await _signInManager.SignOutAsync();
    }
}
