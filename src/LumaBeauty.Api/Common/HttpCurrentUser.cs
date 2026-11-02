using System.Security.Claims;
using LumaBeauty.Application.Common;

namespace LumaBeauty.Api.Common;

public sealed class HttpCurrentUser : ICurrentUser
{
    private readonly IHttpContextAccessor _accessor;

    public HttpCurrentUser(IHttpContextAccessor accessor) => _accessor = accessor;

    public string? Id => _accessor.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier);

    public string? Role
    {
        get
        {
            var user = _accessor.HttpContext?.User;
            if (user?.Identity?.IsAuthenticated != true)
            {
                return null;
            }

            return user.IsInRole("admin") ? "admin" : "customer";
        }
    }

    public bool IsAuthenticated => _accessor.HttpContext?.User.Identity?.IsAuthenticated == true;

    public bool IsAdmin => _accessor.HttpContext?.User.IsInRole("admin") == true;
}

public sealed record Viewer(string? CustomerId, string? GuestSessionId)
{
    public bool IsKnown => CustomerId is not null || GuestSessionId is not null;
}

public sealed class ViewerResolver
{
    private readonly ICurrentUser _currentUser;
    private readonly IGuestSessionStore _guests;
    private readonly IHttpContextAccessor _accessor;

    public ViewerResolver(ICurrentUser currentUser, IGuestSessionStore guests, IHttpContextAccessor accessor)
    {
        _currentUser = currentUser;
        _guests = guests;
        _accessor = accessor;
    }

    public async Task<Viewer> ResolveAsync(CancellationToken cancellationToken = default)
    {
        var customerId = _currentUser.IsAuthenticated ? _currentUser.Id : null;

        string? guestSessionId = null;
        var context = _accessor.HttpContext;
        if (context is not null
            && context.Request.Cookies.TryGetValue(GuestCookie.Name, out var secret)
            && !string.IsNullOrEmpty(secret))
        {
            guestSessionId = await _guests.ResolveAsync(secret, cancellationToken);
        }

        return new Viewer(customerId, guestSessionId);
    }
}

public static class GuestCookie
{
    public const string Name = "luma_guest";

    public static CookieOptions Options(bool secure, DateTimeOffset expires) => new()
    {
        HttpOnly = true,
        Secure = secure,
        SameSite = SameSiteMode.Lax,
        Path = "/",
        IsEssential = true,
        Expires = expires
    };
}
