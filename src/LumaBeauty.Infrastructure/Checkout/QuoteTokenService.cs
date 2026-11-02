using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LumaBeauty.Application.Common;

namespace LumaBeauty.Infrastructure.Checkout;

public sealed record QuoteSigningKey(string Value);

public sealed class QuoteTokenService : IQuoteTokenService
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly byte[] _key;

    public QuoteTokenService(QuoteSigningKey key) =>
        _key = Encoding.UTF8.GetBytes(key.Value);

    public string Create(QuotePayload payload)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(payload, SerializerOptions);
        var signature = HMACSHA256.HashData(_key, body);
        return "v1." + Base64Url(body) + "." + Base64Url(signature);
    }

    public bool TryRead(string? token, out QuotePayload? payload)
    {
        payload = null;
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        var parts = token.Split('.');
        if (parts.Length != 3 || parts[0] != "v1")
        {
            return false;
        }

        try
        {
            var body = FromBase64Url(parts[1]);
            var signature = FromBase64Url(parts[2]);
            var expected = HMACSHA256.HashData(_key, body);

            if (!CryptographicOperations.FixedTimeEquals(signature, expected))
            {
                return false;
            }

            payload = JsonSerializer.Deserialize<QuotePayload>(body, SerializerOptions);
            return payload is not null;
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            return false;
        }
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromBase64Url(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        switch (padded.Length % 4)
        {
            case 2: padded += "=="; break;
            case 3: padded += "="; break;
        }

        return Convert.FromBase64String(padded);
    }
}
