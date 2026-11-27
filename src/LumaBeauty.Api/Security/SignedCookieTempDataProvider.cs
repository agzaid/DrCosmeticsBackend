using System.Text;
using System.Text.Json;
using LumaBeauty.Infrastructure.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using System.Security.Cryptography;

namespace LumaBeauty.Api.Security;

/// <summary>
/// TempData (the one-shot notices the administration pages show after a redirect) in a cookie that is signed, not
/// encrypted, with a key derived from <c>Jwt:SigningKey</c>. The framework's own cookie provider encrypts with the
/// data-protection key ring; this one needs only the configured secret. A notice is text addressed to the person who
/// is about to read it, so being readable by them costs nothing, and the signature stops them writing their own.
/// Values must be strings: that is all the application stores.
/// </summary>
public sealed class SignedCookieTempDataProvider : ITempDataProvider
{
    private readonly CookieTempDataProviderOptions _options;
    private readonly AuthKeys _keys;

    public SignedCookieTempDataProvider(IOptions<CookieTempDataProviderOptions> options, AuthKeys keys)
    {
        _options = options.Value;
        _keys = keys;
    }

    public IDictionary<string, object?> LoadTempData(HttpContext context)
    {
        var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (!context.Request.Cookies.TryGetValue(_options.Cookie.Name!, out var cookie) || string.IsNullOrEmpty(cookie))
        {
            return result;
        }

        // Read once, then gone: a refresh must not show the notice again.
        context.Response.Cookies.Delete(_options.Cookie.Name!, _options.Cookie.Build(context));

        var parts = cookie.Split('.');
        if (parts.Length != 2)
        {
            return result;
        }

        try
        {
            var payload = WebEncoders.Base64UrlDecode(parts[0]);
            var signature = WebEncoders.Base64UrlDecode(parts[1]);
            if (!CryptographicOperations.FixedTimeEquals(_keys.Sign("tempdata", payload), signature))
            {
                return result;
            }

            var values = JsonSerializer.Deserialize<Dictionary<string, string>>(payload);
            foreach (var (key, value) in values ?? [])
            {
                result[key] = value;
            }
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            result.Clear();
        }

        return result;
    }

    public void SaveTempData(HttpContext context, IDictionary<string, object?> values)
    {
        if (values.Count == 0)
        {
            return;
        }

        var strings = new Dictionary<string, string>(values.Count);
        foreach (var (key, value) in values)
        {
            strings[key] = value as string
                ?? throw new InvalidOperationException($"TempData '{key}' must be a string.");
        }

        var payload = JsonSerializer.SerializeToUtf8Bytes(strings);
        var cookie = WebEncoders.Base64UrlEncode(payload) + "." + WebEncoders.Base64UrlEncode(_keys.Sign("tempdata", payload));
        context.Response.Cookies.Append(_options.Cookie.Name!, cookie, _options.Cookie.Build(context));
    }
}
