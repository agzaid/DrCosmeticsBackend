using System.Security.Cryptography;
using System.Text;
using LumaBeauty.Infrastructure.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace LumaBeauty.Api.Security;

/// <summary>
/// Forgery protection without the data-protection key ring: a signed double-submit token. The cookie holds a random
/// seed; the request token (form field or <c>X-XSRF-TOKEN</c> header) is an HMAC of that seed under a key derived from
/// <c>Jwt:SigningKey</c>. A forged cross-site request cannot read the cookie or compute the HMAC, and a cookie planted
/// from a sibling sub-domain is useless without the matching HMAC.
/// <para>
/// It implements the framework's <see cref="IAntiforgery"/>, so the form tag helper, <c>AutoValidateAntiforgeryToken</c>,
/// the layout's <c>csrf-token</c> meta tag and <c>GET /api/v1/auth/csrf</c> all keep working unchanged. Names and cookie
/// flags still come from <c>AddAntiforgery</c> in Program.
/// </para>
/// </summary>
public sealed class SignedAntiforgery : IAntiforgery
{
    private const int SeedBytes = 32;
    private static readonly object SeedKey = new();
    private static readonly object CookieSentKey = new();

    private readonly AntiforgeryOptions _options;
    private readonly AuthKeys _keys;

    public SignedAntiforgery(IOptions<AntiforgeryOptions> options, AuthKeys keys)
    {
        _options = options.Value;
        _keys = keys;
    }

    public AntiforgeryTokenSet GetAndStoreTokens(HttpContext httpContext)
    {
        var set = GetTokens(httpContext, out var needsCookie);
        if (needsCookie)
        {
            httpContext.Response.Cookies.Append(
                _options.Cookie.Name!, set.CookieToken!, _options.Cookie.Build(httpContext));
            httpContext.Items[CookieSentKey] = true;
        }

        // A page that embeds a token must never be served from a cache.
        httpContext.Response.Headers[HeaderNames.CacheControl] = "no-cache, no-store";
        httpContext.Response.Headers[HeaderNames.Pragma] = "no-cache";
        return set;
    }

    public AntiforgeryTokenSet GetTokens(HttpContext httpContext) => GetTokens(httpContext, out _);

    public void SetCookieTokenAndHeader(HttpContext httpContext) => GetAndStoreTokens(httpContext);

    public async Task<bool> IsRequestValidAsync(HttpContext httpContext)
    {
        try
        {
            await ValidateRequestAsync(httpContext);
            return true;
        }
        catch (AntiforgeryValidationException)
        {
            return false;
        }
    }

    public async Task ValidateRequestAsync(HttpContext httpContext)
    {
        if (!httpContext.Request.Cookies.TryGetValue(_options.Cookie.Name!, out var seed) || !IsSeed(seed))
        {
            throw new AntiforgeryValidationException("The anti-forgery cookie token is missing or invalid.");
        }

        var presented = httpContext.Request.Headers[_options.HeaderName!].FirstOrDefault();
        if (string.IsNullOrEmpty(presented) && httpContext.Request.HasFormContentType)
        {
            var form = await httpContext.Request.ReadFormAsync(httpContext.RequestAborted);
            presented = form[_options.FormFieldName].FirstOrDefault();
        }

        if (string.IsNullOrEmpty(presented) || !Matches(seed, presented, httpContext))
        {
            throw new AntiforgeryValidationException("The anti-forgery request token is missing or does not match.");
        }
    }

    private AntiforgeryTokenSet GetTokens(HttpContext httpContext, out bool needsCookie)
    {
        httpContext.Request.Cookies.TryGetValue(_options.Cookie.Name!, out var held);

        if (!httpContext.Items.TryGetValue(SeedKey, out var cached))
        {
            cached = IsSeed(held)
                ? held
                : WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(SeedBytes));
            httpContext.Items[SeedKey] = cached;
        }

        var seed = (string)cached!;

        // The cookie goes out once per request, and only when the browser did not already hold this seed.
        needsCookie = !httpContext.Items.ContainsKey(CookieSentKey) && held != seed;
        return new AntiforgeryTokenSet(Token(seed, httpContext), seed, _options.FormFieldName, _options.HeaderName);
    }

    private string Token(string seed, HttpContext httpContext) =>
        WebEncoders.Base64UrlEncode(_keys.Sign("csrf", Encoding.UTF8.GetBytes(seed + "|" + UserId(httpContext))));

    private bool Matches(string seed, string presented, HttpContext httpContext) =>
        CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(Token(seed, httpContext)), Encoding.UTF8.GetBytes(presented));

    /// <summary>A token is bound to the signed-in account (empty when anonymous), so one captured before a login or
    /// belonging to another account stops working.</summary>
    private static string UserId(HttpContext httpContext) =>
        httpContext.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? string.Empty;

    private static bool IsSeed(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 64)
        {
            return false;
        }

        try
        {
            return WebEncoders.Base64UrlDecode(value).Length == SeedBytes;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
