using System.Text;
using System.Text.Json;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;

namespace LumaBeauty.Infrastructure.PriceScraping;

/// <summary>The price a product page shows, and which of the page's own descriptions it was read from.</summary>
/// <param name="Strategy">One of "json-ld", "meta", "microdata", "markup".</param>
public sealed record ParsedPrice(decimal Price, string? Currency, string Strategy, string? Title);

/// <summary>
/// Reads the price out of a product page. Structured data the shop publishes for search engines is trusted before
/// anything that has to be guessed from layout, so a redesign of the page rarely changes the answer.
/// </summary>
public static class PricePageParser
{
    private const int MaxHtmlLength = 16 * 1024 * 1024;
    private const int MaxJsonLdLength = 1024 * 1024;
    private const int MaxTitleLength = 200;

    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        MaxDepth = 32,
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip
    };

    // Order matters: the amount of a priceToPay block is what the buyer is charged; the others are fallbacks for older layouts.
    private static readonly string[] AmazonSelectors =
    [
        ".priceToPay .a-offscreen",
        "#corePrice_feature_div .a-price:not(.a-text-price) .a-offscreen",
        "#corePriceDisplay_desktop_feature_div .a-price:not(.a-text-price) .a-offscreen",
        "#priceblock_dealprice",
        "#priceblock_ourprice",
        "#price_inside_buybox"
    ];

    private static readonly string[] UnavailableSuffixes = ["OutOfStock", "SoldOut", "Discontinued"];
    private static readonly string[] ListPriceSuffixes = ["ListPrice", "StrikethroughPrice", "MSRP", "SRP", "MinimumAdvertisedPrice"];
    private static readonly string[] SchemaPrefixes = ["https://schema.org/", "http://schema.org/"];

    /// <summary>Reads the price a product page shows; null when there is none. Never throws.</summary>
    public static ParsedPrice? Parse(string html, Uri pageUrl)
    {
        if (string.IsNullOrEmpty(html) || html.Length > MaxHtmlLength)
        {
            return null;
        }

        try
        {
            var page = new Page(new HtmlParser().ParseDocument(html), pageUrl);

            foreach (var (name, strategy) in Strategies)
            {
                Found? found;
                try
                {
                    found = strategy(page);
                }
                catch (Exception)
                {
                    // Hostile or broken markup in one place must not hide a good price found by the next strategy.
                    continue;
                }

                if (found is not null)
                {
                    return new ParsedPrice(found.Price, found.Currency, name, TitleOf(page, found.Name));
                }
            }
        }
        catch (Exception)
        {
            return null;
        }

        return null;
    }

    private static readonly (string Name, Func<Page, Found?> Run)[] Strategies =
    [
        ("json-ld", FromJsonLd),
        ("meta", FromMeta),
        ("microdata", FromMicrodata),
        ("markup", FromMarkup)
    ];

    private sealed record Found(decimal Price, string? Currency, string? Name = null);

    private sealed record OfferPrice(decimal Price, string? Currency, bool Available);

    private sealed class Page(IHtmlDocument document, Uri? url)
    {
        private Dictionary<string, string>? meta;

        public IHtmlDocument Document { get; } = document;

        public Uri? Url { get; } = url;

        /// <summary>Every meta tag by its property or name (first one wins), values trimmed and never blank.</summary>
        public Dictionary<string, string> Meta => meta ??= BuildMeta(Document);

        private static Dictionary<string, string> BuildMeta(IHtmlDocument document)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var element in document.QuerySelectorAll("meta"))
            {
                var content = element.GetAttribute("content")?.Trim();
                if (string.IsNullOrEmpty(content))
                {
                    continue;
                }

                foreach (var attribute in new[] { "property", "name" })
                {
                    var key = element.GetAttribute(attribute)?.Trim();
                    if (!string.IsNullOrEmpty(key))
                    {
                        result.TryAdd(key, content);
                    }
                }
            }

            return result;
        }
    }

    // ---------------------------------------------------------------- json-ld

    private static Found? FromJsonLd(Page page)
    {
        foreach (var script in page.Document.QuerySelectorAll("script"))
        {
            if (!IsJsonLd(script.GetAttribute("type")))
            {
                continue;
            }

            var text = script.TextContent;
            if (text.Length > MaxJsonLdLength)
            {
                continue;
            }

            JsonDocument json;
            try
            {
                json = JsonDocument.Parse(StripWrappers(text), JsonOptions);
            }
            catch (JsonException)
            {
                continue;
            }

            using (json)
            {
                var found = Walk(json.RootElement, insideItemList: false);
                if (found is not null)
                {
                    return found;
                }
            }
        }

        return null;
    }

    private static bool IsJsonLd(string? type)
    {
        if (type is null)
        {
            return false;
        }

        var semicolon = type.IndexOf(';');
        var mediaType = (semicolon >= 0 ? type[..semicolon] : type).Trim();
        return mediaType.Equals("application/ld+json", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Removes the whitespace, BOM, HTML comment and CDATA wrappers some CMSs put around the JSON.</summary>
    private static string StripWrappers(string text)
    {
        int before;
        do
        {
            before = text.Length;
            text = text.Trim().Trim('\uFEFF').Trim();
            text = RemovePrefix(text, "<!--");
            text = RemovePrefix(text, "//<![CDATA[");
            text = RemovePrefix(text, "<![CDATA[");
            text = RemoveSuffix(text, "-->");
            text = RemoveSuffix(text, "//]]>");
            text = RemoveSuffix(text, "]]>");
        }
        while (text.Length != before);

        return text;
    }

    private static string RemovePrefix(string text, string prefix) =>
        text.StartsWith(prefix, StringComparison.Ordinal) ? text[prefix.Length..] : text;

    private static string RemoveSuffix(string text, string suffix) =>
        text.EndsWith(suffix, StringComparison.Ordinal) ? text[..^suffix.Length] : text;

    /// <summary>
    /// Depth-first over every property so a product is found wherever the shop nested it (@graph, mainEntity, ...).
    /// Products listed inside an ItemList are skipped: that is a category page, and one of its items is not "the" price.
    /// A product node is final: what is nested inside it (related, similar or accessory products) is somebody else's
    /// price, so a product without a price of its own means "no price", never "take the next product in it".
    /// </summary>
    private static Found? Walk(JsonElement node, bool insideItemList)
    {
        switch (node.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var item in node.EnumerateArray())
                {
                    var found = Walk(item, insideItemList);
                    if (found is not null)
                    {
                        return found;
                    }
                }

                return null;

            case JsonValueKind.Object:
                if (!insideItemList && HasType(node, IsProductType))
                {
                    return FromProduct(node);
                }

                var isItemList = HasType(node, type => type.Equals("ItemList", StringComparison.OrdinalIgnoreCase));
                foreach (var property in node.EnumerateObject())
                {
                    var childInsideItemList = insideItemList || (isItemList && property.NameEquals("itemListElement"));
                    var found = Walk(property.Value, childInsideItemList);
                    if (found is not null)
                    {
                        return found;
                    }
                }

                return null;

            default:
                return null;
        }
    }

    private static bool IsProductType(string type) =>
        type.Equals("Product", StringComparison.OrdinalIgnoreCase)
        || type.Equals("ProductGroup", StringComparison.OrdinalIgnoreCase)
        || type.Equals("IndividualProduct", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when "@type" (a string or an array of strings, optionally schema.org-prefixed) satisfies the test.</summary>
    private static bool HasType(JsonElement node, Func<string, bool> test)
    {
        if (!node.TryGetProperty("@type", out var type))
        {
            return false;
        }

        if (type.ValueKind == JsonValueKind.String)
        {
            return test(WithoutSchemaPrefix(type.GetString() ?? string.Empty));
        }

        if (type.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in type.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && test(WithoutSchemaPrefix(item.GetString() ?? string.Empty)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string WithoutSchemaPrefix(string type)
    {
        type = type.Trim();
        foreach (var prefix in SchemaPrefixes)
        {
            if (type.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return type[prefix.Length..];
            }
        }

        return type;
    }

    private static Found? FromProduct(JsonElement product)
    {
        var offers = new List<OfferPrice>();
        CollectOffers(product, offers, depth: 0);

        // A product group is often priced only through its variants.
        if (offers.Count == 0 && product.TryGetProperty("hasVariant", out var variants))
        {
            foreach (var variant in ObjectsIn(variants))
            {
                CollectOffers(variant, offers, depth: 0);
            }
        }

        if (offers.Count == 0)
        {
            return null;
        }

        // A sold-out offer still has a price, but one that can be bought wins when there is one.
        var chosen = offers.Find(offer => offer.Available) ?? offers[0];
        var name = product.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String
            ? nameElement.GetString()
            : null;
        return new Found(chosen.Price, chosen.Currency, name);
    }

    private static void CollectOffers(JsonElement owner, List<OfferPrice> into, int depth)
    {
        if (depth > 4 || !owner.TryGetProperty("offers", out var offers))
        {
            return;
        }

        foreach (var offer in ObjectsIn(offers))
        {
            if (TryReadOffer(offer, out var priced))
            {
                into.Add(priced);
            }
            else
            {
                // An AggregateOffer without its own figure may list the offers it summarises.
                CollectOffers(offer, into, depth + 1);
            }
        }
    }

    private static IEnumerable<JsonElement> ObjectsIn(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            yield return value;
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object)
                {
                    yield return item;
                }
            }
        }
    }

    private static bool TryReadOffer(JsonElement offer, out OfferPrice result)
    {
        result = null!;
        var specs = OrderedSpecifications(offer);

        decimal price;
        string? currency = null;
        if (!TryReadAmount(offer, "price", out price) && !TryReadAmount(offer, "lowPrice", out price))
        {
            var found = false;
            price = 0;
            foreach (var spec in specs)
            {
                if (TryReadAmount(spec, "price", out price))
                {
                    currency = NormaliseCurrency(StringProperty(spec, "priceCurrency"));
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                return false;
            }
        }

        currency ??= NormaliseCurrency(StringProperty(offer, "priceCurrency"));
        if (currency is null)
        {
            foreach (var spec in specs)
            {
                currency = NormaliseCurrency(StringProperty(spec, "priceCurrency"));
                if (currency is not null)
                {
                    break;
                }
            }
        }

        var availability = StringProperty(offer, "availability");
        var available = availability is null || !EndsWithAny(availability.Trim(), UnavailableSuffixes);
        result = new OfferPrice(price, currency, available);
        return true;
    }

    /// <summary>Price specifications of an offer, the ones that are not a list/strikethrough price first.</summary>
    private static List<JsonElement> OrderedSpecifications(JsonElement offer)
    {
        var current = new List<JsonElement>();
        var struck = new List<JsonElement>();
        if (offer.TryGetProperty("priceSpecification", out var specifications))
        {
            foreach (var spec in ObjectsIn(specifications))
            {
                var priceType = StringProperty(spec, "priceType");
                (priceType is not null && EndsWithAny(priceType.Trim(), ListPriceSuffixes) ? struck : current).Add(spec);
            }
        }

        current.AddRange(struck);
        return current;
    }

    private static bool TryReadAmount(JsonElement owner, string name, out decimal price)
    {
        price = 0;
        if (!owner.TryGetProperty(name, out var value))
        {
            return false;
        }

        // The raw token is read (not GetDecimal) so a number and its string form take exactly the same rules.
        return value.ValueKind switch
        {
            JsonValueKind.String => PriceNumber.TryParse(value.GetString(), out price),
            JsonValueKind.Number => PriceNumber.TryParse(value.GetRawText(), out price),
            _ => false
        };
    }

    private static string? StringProperty(JsonElement owner, string name) =>
        owner.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool EndsWithAny(string value, string[] suffixes)
    {
        foreach (var suffix in suffixes)
        {
            if (value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A currency code is exactly three ASCII letters; anything else ("euro", "€") is not trusted as one.</summary>
    private static string? NormaliseCurrency(string? value)
    {
        var trimmed = value?.Trim();
        if (trimmed is not { Length: 3 })
        {
            return null;
        }

        foreach (var c in trimmed)
        {
            if (!char.IsAsciiLetter(c))
            {
                return null;
            }
        }

        return trimmed.ToUpperInvariant();
    }

    // ---------------------------------------------------------------- meta

    private static Found? FromMeta(Page page)
    {
        var meta = page.Meta;
        var regular = FirstValidMeta(meta, "product:price:amount", "og:price:amount");
        var sale = FirstValidMeta(meta, "product:sale_price:amount", "og:sale_price:amount");

        // A "sale" above the regular price is a mislabelled field, not a discount.
        var winner = sale is not null && (regular is null || sale.Value.Price <= regular.Value.Price) ? sale : regular;
        if (winner is null)
        {
            return null;
        }

        var family = winner.Value.Key[..winner.Value.Key.IndexOf(':')];
        var kind = winner.Value.Key.Contains("sale_price", StringComparison.Ordinal) ? "sale_price" : "price";
        var otherFamily = family == "product" ? "og" : "product";

        string[] currencyKeys =
        [
            $"{family}:{kind}:currency",
            $"{family}:price:currency",
            $"{otherFamily}:{kind}:currency",
            $"{otherFamily}:price:currency"
        ];

        string? currency = null;
        foreach (var key in currencyKeys)
        {
            if (meta.TryGetValue(key, out var raw) && NormaliseCurrency(raw) is { } code)
            {
                currency = code;
                break;
            }
        }

        return new Found(winner.Value.Price, currency);
    }

    private static (string Key, decimal Price)? FirstValidMeta(Dictionary<string, string> meta, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (meta.TryGetValue(key, out var text) && PriceNumber.TryParse(text, out var price))
            {
                return (key, price);
            }
        }

        return null;
    }

    // ---------------------------------------------------------------- microdata

    private static Found? FromMicrodata(Page page)
    {
        var inOffer = new List<(IElement Element, IElement Scope)>();
        var elsewhere = new List<IElement>();
        foreach (var element in page.Document.QuerySelectorAll("[itemprop~='price']"))
        {
            var scope = OfferScope(element);
            if (scope is not null)
            {
                inOffer.Add((element, scope));
            }
            else
            {
                elsewhere.Add(element);
            }
        }

        foreach (var (element, scope) in inOffer)
        {
            if (TryReadMicrodata(element, scope) is { } found)
            {
                return found;
            }
        }

        foreach (var element in elsewhere)
        {
            if (TryReadMicrodata(element, null) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static IElement? OfferScope(IElement element)
    {
        for (var ancestor = element.ParentElement; ancestor is not null; ancestor = ancestor.ParentElement)
        {
            var type = ancestor.GetAttribute("itemtype");
            if (type is not null
                && (type.Contains("schema.org/Offer", StringComparison.OrdinalIgnoreCase)
                    || type.Contains("AggregateOffer", StringComparison.OrdinalIgnoreCase)))
            {
                return ancestor;
            }
        }

        return null;
    }

    private static Found? TryReadMicrodata(IElement element, IElement? scope)
    {
        var value = FirstNonBlank(element.GetAttribute("content"), element.GetAttribute("value"), element.TextContent);
        if (!PriceNumber.TryParse(value, out var price))
        {
            return null;
        }

        string? currency = null;
        if (scope is not null)
        {
            foreach (var candidate in scope.QuerySelectorAll("[itemprop~='priceCurrency']"))
            {
                currency = NormaliseCurrency(FirstNonBlank(candidate.GetAttribute("content"), candidate.TextContent));
                if (currency is not null)
                {
                    break;
                }
            }
        }

        return new Found(price, currency ?? PriceNumber.CurrencyIn(element.TextContent));
    }

    private static string? FirstNonBlank(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return null;
    }

    // ---------------------------------------------------------------- markup

    /// <summary>
    /// Last resort, and only for Amazon, whose pages carry no structured price. Reading layout on other hosts would
    /// turn any "price-looking" number (shipping, a related item) into the product's price.
    /// </summary>
    private static Found? FromMarkup(Page page)
    {
        if (page.Url is null || !IsAmazonHost(page.Url.Host))
        {
            return null;
        }

        for (var i = 0; i < AmazonSelectors.Length; i++)
        {
            foreach (var element in page.Document.QuerySelectorAll(AmazonSelectors[i]))
            {
                // A struck-through list price sits beside the real one and must never be read as it.
                if (element.Closest(".a-text-price, [data-a-strike='true']") is not null)
                {
                    continue;
                }

                var scope = element.Closest(".a-price") ?? element.ParentElement;
                var text = element.TextContent;
                if (i == 0 && string.IsNullOrWhiteSpace(text))
                {
                    text = VisibleAmount(scope);
                }

                if (!PriceNumber.TryParse(text, out var price))
                {
                    continue;
                }

                var currency = PriceNumber.CurrencyIn(text)
                    ?? PriceNumber.CurrencyIn(scope?.QuerySelector(".a-price-symbol")?.TextContent);
                return new Found(price, currency);
            }
        }

        return null;
    }

    /// <summary>Amazon sometimes leaves the accessible ".a-offscreen" text empty and shows the amount in two spans.</summary>
    private static string? VisibleAmount(IElement? price)
    {
        var whole = price?.QuerySelector(".a-price-whole")?.TextContent;
        if (string.IsNullOrWhiteSpace(whole))
        {
            return null;
        }

        return whole.Trim() + price!.QuerySelector(".a-price-fraction")?.TextContent.Trim();
    }

    /// <summary>True for amazon.&lt;tld&gt; and any subdomain of it (amazon.eg, www.amazon.com, smile.amazon.co.uk).</summary>
    private static bool IsAmazonHost(string host)
    {
        var labels = host.ToLowerInvariant().Split('.', StringSplitOptions.RemoveEmptyEntries);

        // amazon.com / amazon.eg / amazon.de
        if (labels.Length >= 2 && labels[^2] == "amazon" && (labels[^1] == "com" || labels[^1].Length == 2))
        {
            return true;
        }

        // amazon.co.uk / amazon.com.au / amazon.com.br: the second-level label must be a registry label, so
        // "amazon.evil.com" is not Amazon.
        return labels.Length >= 3
            && labels[^3] == "amazon"
            && labels[^2] is "co" or "com"
            && labels[^1].Length == 2;
    }

    // ---------------------------------------------------------------- title

    private static string? TitleOf(Page page, string? productName)
    {
        try
        {
            return CleanTitle(productName)
                ?? (page.Meta.TryGetValue("og:title", out var ogTitle) ? CleanTitle(ogTitle) : null)
                ?? CleanTitle(page.Document.QuerySelector("title")?.TextContent);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>One line of printable text, at most 200 characters; null when nothing is left.</summary>
    private static string? CleanTitle(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var builder = new StringBuilder();
        var pendingSpace = false;
        foreach (var c in text)
        {
            if (builder.Length >= MaxTitleLength)
            {
                break;
            }

            if (char.IsWhiteSpace(c))
            {
                pendingSpace = builder.Length > 0;
            }
            else if (!char.IsControl(c))
            {
                if (pendingSpace)
                {
                    builder.Append(' ');
                    pendingSpace = false;
                }

                builder.Append(c);
            }
        }

        if (builder.Length > MaxTitleLength)
        {
            builder.Length = MaxTitleLength;
        }

        // Never leave half of a surrogate pair at the cut.
        if (builder.Length > 0 && char.IsHighSurrogate(builder[^1]))
        {
            builder.Length--;
        }

        var title = builder.ToString().TrimEnd();
        return title.Length == 0 ? null : title;
    }
}
