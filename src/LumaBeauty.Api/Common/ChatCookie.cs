namespace LumaBeauty.Api.Common;

/// <summary>
/// The cookie that opens a visitor's shopping-assistant session. It holds a random 256-bit secret and nothing else. It is
/// <c>HttpOnly</c> (a script cannot read it), <c>Secure</c> outside development, and its path is the assistant's API alone, so
/// the browser does not send it with any other request the storefront makes.
/// </summary>
public static class ChatCookie
{
    public const string Name = "luma_chat";

    public const string Path = "/api/v1/chat";

    public static CookieOptions Options(bool secure, DateTimeOffset expires) => new()
    {
        HttpOnly = true,
        Secure = secure,
        SameSite = SameSiteMode.Lax,
        Path = Path,
        IsEssential = true,
        Expires = expires
    };

    /// <summary>Options that match the cookie's attributes, which is what deleting one requires.</summary>
    public static CookieOptions ForDeletion(bool secure) => new()
    {
        HttpOnly = true,
        Secure = secure,
        SameSite = SameSiteMode.Lax,
        Path = Path,
        IsEssential = true
    };
}
