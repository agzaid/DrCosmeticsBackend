using System.Text.Json;

namespace LumaBeauty.Infrastructure.PriceScraping;

/// <summary>Reads Shopify product JSON before falling back to the rendered product page.</summary>
public sealed class ShopifyPageSource : IPageSource
{
    private readonly HttpPageSource _http;

    public ShopifyPageSource(HttpPageSource http) => _http = http;

    public string Engine => "shopify";

    public bool IsAvailable => _http.IsAvailable;

    public bool CanHandle(Uri url) => TryCreateEndpoint(url, out _);

    public Task<PageResult> GetAsync(Uri url, CancellationToken cancellationToken) =>
        TryCreateEndpoint(url, out var endpoint)
            ? _http.GetAsync(endpoint, cancellationToken)
            : Task.FromResult(PageResult.Failure(PageStatus.Failed));

    internal static bool TryCreateEndpoint(Uri url, out Uri endpoint)
    {
        endpoint = null!;
        if (!url.IsAbsoluteUri || url.Scheme is not ("http" or "https"))
        {
            return false;
        }

        var segments = url.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var productIndex = Array.FindIndex(segments, segment =>
            segment.Equals("products", StringComparison.OrdinalIgnoreCase));
        if (productIndex < 0 || productIndex + 1 >= segments.Length)
        {
            return false;
        }

        var handle = segments[productIndex + 1];
        if (string.IsNullOrWhiteSpace(handle) || handle.Contains('.'))
        {
            return false;
        }

        var builder = new UriBuilder(url)
        {
            Path = string.Join('/', segments[..(productIndex + 1)]) + "/" + handle + ".js",
            Query = string.Empty,
            Fragment = string.Empty
        };
        endpoint = builder.Uri;
        return true;
    }
}

/// <summary>Parses Shopify's product.js payload, where prices are integer minor units.</summary>
public static class ShopifyProductParser
{
    private const int MaxJsonLength = 4 * 1024 * 1024;

    public static ParsedPrice? Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaxJsonLength)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var price = ReadDecimal(root, "price") ?? ReadDecimal(root, "price_min");
            if (price is null || price < 0)
            {
                return null;
            }

            var currency = root.TryGetProperty("currency", out var currencyValue)
                && currencyValue.ValueKind == JsonValueKind.String
                ? currencyValue.GetString()
                : "EGP";
            var title = root.TryGetProperty("title", out var titleValue)
                && titleValue.ValueKind == JsonValueKind.String
                ? titleValue.GetString()
                : null;

            return new ParsedPrice(price.Value / 100m, currency, "shopify-json", title);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static decimal? ReadDecimal(JsonElement root, string property)
    {
        if (!root.TryGetProperty(property, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number))
        {
            return number;
        }

        if (value.ValueKind == JsonValueKind.String
            && decimal.TryParse(value.GetString(), System.Globalization.NumberStyles.Number,
                System.Globalization.CultureInfo.InvariantCulture, out var text))
        {
            return text;
        }

        return null;
    }
}
