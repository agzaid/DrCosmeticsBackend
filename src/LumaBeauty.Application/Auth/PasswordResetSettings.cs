namespace LumaBeauty.Application.Auth;

/// <param name="LinkBaseUrl">The storefront's public address, as written in a reset link. Empty when not configured.</param>
/// <param name="TokenLifetimeMinutes">
/// How long a reset link works. The identity token provider is given the same lifetime, so the text of the email and the
/// token agree.
/// </param>
public sealed record PasswordResetSettings(string? LinkBaseUrl, int TokenLifetimeMinutes)
{
    /// <summary>
    /// True when the link base is an absolute http or https address. Anything else would put a link into the mail that no
    /// mail program can open, so it counts as not configured.
    /// </summary>
    public bool HasLinkBase =>
        Uri.TryCreate(LinkBaseUrl?.Trim(), UriKind.Absolute, out var address)
        && (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp);

    /// <summary>
    /// The address the customer opens. The data sits in the fragment, so it never reaches a server log or a Referer
    /// header; the storefront reads it and removes it from the address bar.
    /// </summary>
    public string BuildLink(string email, string token) =>
        $"{LinkBaseUrl!.Trim().TrimEnd('/')}/#reset-password?email={Uri.EscapeDataString(email)}&token={Uri.EscapeDataString(token)}";
}
