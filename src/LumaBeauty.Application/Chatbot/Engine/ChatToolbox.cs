using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using LumaBeauty.Application.Chatbot;

namespace LumaBeauty.Application.Chatbot.Engine;

/// <summary>What one customer turn has built up while its tool calls run.</summary>
public sealed class ChatToolContext
{
    /// <summary>The most products one reply may put on the customer's screen.</summary>
    public const int MaxShown = 4;

    private readonly List<ChatProductFact> _shown = new();

    public ChatToolContext(string uiLanguage, decimal? budgetMaxEgp)
    {
        UiLanguage = uiLanguage == "ar" ? "ar" : "en";
        BudgetMaxEgp = budgetMaxEgp;
    }

    public string UiLanguage { get; }

    /// <summary>The customer's budget from the questionnaire, if they gave one.</summary>
    public decimal? BudgetMaxEgp { get; }

    /// <summary>The products the model has chosen to show, verified against the catalogue, in the order chosen.</summary>
    public IReadOnlyList<ChatProductFact> Shown => _shown;

    internal bool TryShow(ChatProductFact product)
    {
        if (_shown.Any(shown => string.Equals(shown.Id, product.Id, StringComparison.Ordinal)))
        {
            return true;
        }

        if (_shown.Count >= MaxShown)
        {
            return false;
        }

        _shown.Add(product);
        return true;
    }
}

public readonly record struct ChatToolOutcome(string ResultJson, bool IsError);

/// <summary>
/// The assistant's tools. They are the only way a model touches the shop, so what they can do is what the model can do:
/// read published, purchasable products, and nominate products to show. There is no tool that writes anything, and none
/// that takes a path, an address, a query or any text that reaches a database or the network unescaped: every argument is
/// parsed from JSON into a bounded value (a short string, a number in range, a list of at most so many items) before use,
/// and a value that does not fit is ignored rather than passed along.
/// </summary>
public sealed class ChatToolbox
{
    public const string SearchProducts = "search_products";
    public const string GetProductDetails = "get_product_details";
    public const string ListBrands = "list_brands";
    public const string ShowProducts = "show_products";

    private const int MaxCandidates = 60;
    private const int DefaultLimit = 5;
    private const int MaxLimit = 8;
    private const int MaxKeywords = 6;
    private const int MaxKeywordLength = 40;
    private const decimal MaxPrice = 10_000_000m;

    private static readonly JsonSerializerOptions Output = new()
    {
        // Arabic stays Arabic (the default escapes it as \uXXXX, which costs several times the tokens).
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly string[] SkinTypes = ["dry", "oily", "combination", "sensitive"];

    public static IReadOnlyList<AiToolDefinition> Definitions { get; } =
    [
        new(
            SearchProducts,
            "Search this store's products that are published and in stock. Use it for any question about what the store sells: "
            + "a type of product, a skin type, a brand, a price range, Egyptian brands, cheaper alternatives, or building a routine. "
            + "Results are real catalogue entries with real prices; nothing else may be recommended.",
            """
            {
              "type": "object",
              "properties": {
                "keywords": {
                  "type": "array", "maxItems": 6, "items": { "type": "string", "maxLength": 40 },
                  "description": "Words matched against product names, brands, types, descriptions and ingredients (any of them). Give BOTH English and Arabic words for the same idea, for example [\"cleanser\", \"غسول\"]. Omit to browse by the filters alone."
                },
                "category": { "type": "string", "description": "The store department: makeup, skincare, haircare, fragrance or tools." },
                "skin_type": { "type": "string", "enum": ["dry", "oily", "combination", "sensitive"], "description": "Only products listed as suitable for this skin type (products for every skin type also match)." },
                "brand": { "type": "string", "description": "A brand name, or part of one." },
                "origin": { "type": "string", "description": "The brand's country of origin, for example \"Egypt\" for Egyptian brands." },
                "min_price": { "type": "number", "minimum": 0, "description": "Lowest price in EGP." },
                "max_price": { "type": "number", "minimum": 0, "description": "Highest price in EGP. When omitted, the customer's budget from the profile is applied." },
                "sort": { "type": "string", "enum": ["relevance", "price_asc", "price_desc", "rating", "best_selling"] },
                "limit": { "type": "integer", "minimum": 1, "maximum": 8, "description": "How many products to return (default 5)." },
                "exclude_ids": { "type": "array", "maxItems": 10, "items": { "type": "string" }, "description": "Product ids to leave out, for example ones already shown." }
              },
              "additionalProperties": false
            }
            """),
        new(
            GetProductDetails,
            "Get the full catalogue entry of one product by id: description, ingredient text as stored, how to use, variants with prices.",
            """
            {
              "type": "object",
              "properties": { "product_id": { "type": "string", "description": "A product id returned by search_products or listed in an earlier [shown_product_ids]." } },
              "required": ["product_id"],
              "additionalProperties": false
            }
            """),
        new(
            ListBrands,
            "List the brands that currently have products in stock, with their country of origin.",
            """{ "type": "object", "properties": {}, "additionalProperties": false }"""),
        new(
            ShowProducts,
            "Put products on the customer's screen as cards. Call this with the ids of the products you recommend (1 to 4), chosen from search results. "
            + "Ids that are not real, published and in stock are rejected. Only products shown this way appear as cards.",
            """
            {
              "type": "object",
              "properties": { "product_ids": { "type": "array", "minItems": 1, "maxItems": 4, "items": { "type": "string" } } },
              "required": ["product_ids"],
              "additionalProperties": false
            }
            """)
    ];

    private readonly IChatCatalog _catalog;

    public ChatToolbox(IChatCatalog catalog) => _catalog = catalog;

    public async Task<ChatToolOutcome> ExecuteAsync(
        AiToolCall call, ChatToolContext context, CancellationToken cancellationToken = default)
    {
        JsonElement arguments;
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(call.ArgumentsJson) ? "{}" : call.ArgumentsJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return Error("arguments_must_be_an_object");
            }

            arguments = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return Error("arguments_are_not_valid_json");
        }

        return call.Name switch
        {
            SearchProducts => await SearchAsync(arguments, context, cancellationToken),
            GetProductDetails => await DetailsAsync(arguments, context, cancellationToken),
            ListBrands => await BrandsAsync(cancellationToken),
            ShowProducts => await ShowAsync(arguments, context, cancellationToken),
            _ => Error("unknown_tool")
        };
    }

    // ---- search_products ---------------------------------------------------------------------------------------------

    private async Task<ChatToolOutcome> SearchAsync(
        JsonElement arguments, ChatToolContext context, CancellationToken cancellationToken)
    {
        var keywords = ReadStrings(arguments, "keywords", MaxKeywords, MaxKeywordLength);
        var category = ReadString(arguments, "category", 40)?.ToLowerInvariant();
        var skinType = ReadString(arguments, "skin_type", 20)?.ToLowerInvariant();
        skinType = skinType is not null && SkinTypes.Contains(skinType) ? skinType : null;
        var brand = ReadString(arguments, "brand", 60);
        var origin = ReadString(arguments, "origin", 60);
        var min = ReadPrice(arguments, "min_price");
        var max = ReadPrice(arguments, "max_price");
        var sort = ParseSort(ReadString(arguments, "sort", 20));
        var limit = Math.Clamp(ReadInt(arguments, "limit") ?? DefaultLimit, 1, MaxLimit);
        var exclude = ReadStrings(arguments, "exclude_ids", 10, 64).Where(ChatHistoryBuilder.IsProductId).ToList();

        if (min is { } low && max is { } high && low > high)
        {
            (min, max) = (high, low);
        }

        // The customer's budget is the default ceiling. The model may pass a higher max_price when the customer has
        // said, in the chat, that they will spend more.
        decimal? appliedBudget = null;
        if (max is null && context.BudgetMaxEgp is { } budget)
        {
            max = budget;
            appliedBudget = budget;
        }

        var candidates = await _catalog.SearchAsync(
            new ChatProductQuery(keywords, category, skinType, brand, origin, min, max, exclude, MaxCandidates),
            cancellationToken);

        var found = ChatProductRanker.Rank(candidates, keywords, skinType, sort).Take(limit).ToList();

        var result = new JsonObject
        {
            ["count"] = found.Count,
            ["applied_budget_cap_egp"] = Num(appliedBudget),
            ["products"] = new JsonArray(found.Select(product => (JsonNode?)Summary(product, context.UiLanguage)).ToArray())
        };

        if (found.Count == 0)
        {
            result["note"] = "No product in stock matched. Try fewer filters, other words, or a higher price; do not invent a product.";
        }

        return Ok(result);
    }

    // ---- get_product_details -----------------------------------------------------------------------------------------

    private async Task<ChatToolOutcome> DetailsAsync(
        JsonElement arguments, ChatToolContext context, CancellationToken cancellationToken)
    {
        var id = ReadString(arguments, "product_id", 64);
        if (!ChatHistoryBuilder.IsProductId(id))
        {
            return Error("product_id_is_not_valid");
        }

        var found = await _catalog.GetAvailableAsync([id!], cancellationToken);
        if (found.Count == 0)
        {
            return Error("product_not_found_or_not_available");
        }

        var product = found[0];
        var details = Summary(product, context.UiLanguage, descriptionLength: 600, ingredientsLength: 900);
        var howToUse = ChatText.CleanCatalogText(Pick(product.HowToUseEn, product.HowToUseAr, context.UiLanguage), 300);
        if (howToUse.Length > 0)
        {
            details["how_to_use"] = howToUse;
        }

        return Ok(details);
    }

    // ---- list_brands -------------------------------------------------------------------------------------------------

    private async Task<ChatToolOutcome> BrandsAsync(CancellationToken cancellationToken)
    {
        var brands = await _catalog.ListBrandsAsync(cancellationToken);
        var items = brands
            .Take(40)
            .Select(brand => (JsonNode?)new JsonObject
            {
                ["name"] = ChatText.CleanCatalogText(brand.Name, 80),
                ["origin"] = ChatText.CleanCatalogText(brand.Origin, 60),
                ["products_in_stock"] = brand.ProductCount
            })
            .ToArray();

        return Ok(new JsonObject { ["brands"] = new JsonArray(items) });
    }

    // ---- show_products -----------------------------------------------------------------------------------------------

    private async Task<ChatToolOutcome> ShowAsync(
        JsonElement arguments, ChatToolContext context, CancellationToken cancellationToken)
    {
        var requested = ReadStrings(arguments, "product_ids", ChatToolContext.MaxShown * 2, 64);
        var rejected = new JsonArray();

        var wellFormed = new List<string>();
        foreach (var id in requested)
        {
            if (ChatHistoryBuilder.IsProductId(id))
            {
                wellFormed.Add(id);
            }
            else
            {
                rejected.Add(new JsonObject { ["id"] = ChatText.Truncate(id, 64), ["reason"] = "not_a_product_id" });
            }
        }

        if (wellFormed.Count == 0 && rejected.Count == 0)
        {
            return Error("product_ids_are_required");
        }

        // The catalogue decides what is real: a product that does not exist, is not published or has nothing in stock is
        // simply not returned, whatever the model believed.
        var available = wellFormed.Count == 0
            ? []
            : await _catalog.GetAvailableAsync(wellFormed.Distinct(StringComparer.Ordinal).ToList(), cancellationToken);
        var byId = available.ToDictionary(product => product.Id, StringComparer.Ordinal);

        foreach (var id in wellFormed.Distinct(StringComparer.Ordinal))
        {
            if (!byId.TryGetValue(id, out var product))
            {
                rejected.Add(new JsonObject { ["id"] = id, ["reason"] = "not_found_or_not_available" });
            }
            else if (!context.TryShow(product))
            {
                rejected.Add(new JsonObject { ["id"] = id, ["reason"] = "too_many_products_shown" });
            }
        }

        var shown = new JsonArray(context.Shown
            .Select(product => (JsonNode?)new JsonObject
            {
                ["id"] = product.Id,
                ["name"] = ChatText.CleanCatalogText(product.NameEn, 120),
                ["name_ar"] = ChatText.CleanCatalogText(product.NameAr, 120),
                ["price_egp"] = Num(product.Price)
            })
            .ToArray());

        var total = context.Shown.Sum(product => product.Price);
        var result = new JsonObject
        {
            ["shown"] = shown,
            ["rejected"] = rejected,
            ["total_price_egp"] = Num(total),
            ["budget_egp"] = Num(context.BudgetMaxEgp),
            ["within_budget"] = context.BudgetMaxEgp is { } budget ? total <= budget : null
        };

        return new ChatToolOutcome(result.ToJsonString(Output), IsError: context.Shown.Count == 0);
    }

    // ---- Shaping a product for a model -------------------------------------------------------------------------------

    private static JsonObject Summary(
        ChatProductFact product, string language, int descriptionLength = 180, int ingredientsLength = 240)
    {
        var item = new JsonObject
        {
            ["id"] = product.Id,
            ["name"] = ChatText.CleanCatalogText(product.NameEn, 120),
            ["name_ar"] = ChatText.CleanCatalogText(product.NameAr, 120),
            ["brand"] = ChatText.CleanCatalogText(product.Brand, 80)
        };

        Add(item, "brand_origin", ChatText.CleanCatalogText(product.BrandOrigin, 60));
        Add(item, "category", ChatText.CleanCatalogText(product.CategorySlug, 40));
        Add(item, "type", ChatText.CleanCatalogText(product.SubCategory, 60));

        item["price_egp"] = Num(product.Price);
        if (product.OriginalPrice is { } was && was > product.Price)
        {
            item["was_price_egp"] = Num(was);
        }

        item["rating"] = Num(product.Rating);
        item["reviews"] = product.ReviewsCount;
        item["skin_types"] = new JsonArray(product.SkinTypes
            .Select(skin => (JsonNode?)JsonValue.Create(ChatText.CleanCatalogText(skin, 20)))
            .ToArray());
        item["in_stock"] = true;
        if (product.TotalStock is > 0 and <= 5)
        {
            item["low_stock"] = true;
        }

        item["variants"] = new JsonArray(product.Variants
            .Take(12)
            .Select(variant =>
            {
                var variantItem = new JsonObject { ["id"] = variant.Id };
                Add(variantItem, "label", VariantLabel(variant, language));
                variantItem["price_egp"] = Num(variant.Price);
                return (JsonNode?)variantItem;
            })
            .ToArray());

        Add(item, "summary", ChatText.CleanCatalogText(Pick(product.DescriptionEn, product.DescriptionAr, language), descriptionLength));

        var ingredients = ChatText.CleanCatalogText(
            Pick(product.IngredientsEn, product.IngredientsAr, language), ingredientsLength, out var truncated);
        if (ingredients.Length > 0)
        {
            item["ingredients"] = ingredients;
            if (truncated)
            {
                item["ingredients_truncated"] = true;
            }
        }
        else
        {
            item["ingredients"] = null;
        }

        return item;
    }

    private static string? VariantLabel(ChatVariantFact variant, string language)
    {
        var shade = ChatText.CleanCatalogText(Pick(variant.ShadeEn, variant.ShadeAr, language), 60);
        var size = ChatText.CleanCatalogText(variant.Size, 30);
        return (shade.Length, size.Length) switch
        {
            (> 0, > 0) => $"{shade} · {size}",
            (> 0, _) => shade,
            (_, > 0) => size,
            _ => null
        };
    }

    /// <summary>The text in the customer's language, or the other one when that is empty.</summary>
    private static string Pick(string? english, string? arabic, string language)
    {
        var preferred = language == "ar" ? arabic : english;
        var other = language == "ar" ? english : arabic;
        return !string.IsNullOrWhiteSpace(preferred) ? preferred : other ?? string.Empty;
    }

    private static void Add(JsonObject target, string name, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            target[name] = value;
        }
    }

    // ---- Reading what a model sent -----------------------------------------------------------------------------------

    private static string? ReadString(JsonElement arguments, string name, int maxLength)
    {
        if (!arguments.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var text = ChatText.CleanUserText(value.GetString(), maxLength).Trim();
        return text.Length == 0 ? null : text;
    }

    private static List<string> ReadStrings(JsonElement arguments, string name, int maxItems, int maxLength)
    {
        var result = new List<string>();
        if (!arguments.TryGetProperty(name, out var value))
        {
            return result;
        }

        // A model sometimes sends one string where a list was asked for; accept it as a list of one.
        if (value.ValueKind == JsonValueKind.String)
        {
            var single = ChatText.CleanUserText(value.GetString(), maxLength).Trim();
            if (single.Length > 0)
            {
                result.Add(single);
            }

            return result;
        }

        if (value.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var item in value.EnumerateArray())
        {
            if (result.Count >= maxItems)
            {
                break;
            }

            if (item.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var text = ChatText.CleanUserText(item.GetString(), maxLength).Trim();
            if (text.Length > 0 && !result.Contains(text, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(text);
            }
        }

        return result;
    }

    private static int? ReadInt(JsonElement arguments, string name)
    {
        if (!arguments.TryGetProperty(name, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
        {
            return number;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var real) && Math.Abs(real) < int.MaxValue)
        {
            return (int)Math.Round(real);
        }

        return value.ValueKind == JsonValueKind.String
            && int.TryParse(NormalizeDigits(value.GetString()), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    /// <summary>A price in EGP: a number or a numeric string (Arabic-Indic digits included), within 0 and ten million, else ignored.</summary>
    private static decimal? ReadPrice(JsonElement arguments, string name)
    {
        if (!arguments.TryGetProperty(name, out var value))
        {
            return null;
        }

        decimal amount;
        if (value.ValueKind == JsonValueKind.Number)
        {
            if (!value.TryGetDecimal(out amount))
            {
                return null;
            }
        }
        else if (value.ValueKind != JsonValueKind.String
            || !decimal.TryParse(NormalizeDigits(value.GetString()), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount))
        {
            return null;
        }

        return amount is >= 0 and <= MaxPrice ? amount : null;
    }

    /// <summary>Arabic-Indic and Persian digits become ASCII ones; separators are dropped. For numbers a model wrote as text.</summary>
    internal static string NormalizeDigits(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new System.Text.StringBuilder(text.Length);
        foreach (var character in text)
        {
            switch (character)
            {
                case >= '\u0660' and <= '\u0669':
                    builder.Append((char)('0' + (character - '\u0660')));
                    break;
                case >= '\u06F0' and <= '\u06F9':
                    builder.Append((char)('0' + (character - '\u06F0')));
                    break;
                case '\u066B':
                    builder.Append('.');
                    break;
                case '\u066C' or ',' or ' ':
                    break;
                default:
                    builder.Append(character);
                    break;
            }
        }

        return builder.ToString().Trim();
    }

    private static ChatProductSort ParseSort(string? sort) => sort?.ToLowerInvariant() switch
    {
        "price_asc" => ChatProductSort.PriceAscending,
        "price_desc" => ChatProductSort.PriceDescending,
        "rating" => ChatProductSort.Rating,
        "best_selling" => ChatProductSort.BestSelling,
        _ => ChatProductSort.Relevance
    };

    /// <summary>A decimal without its trailing zeros (250.00 becomes 250): fewer tokens for the model, and how a person writes a price.</summary>
    private static decimal Num(decimal value) => value / 1.0000000000000000000000000000m;

    private static decimal? Num(decimal? value) => value is { } number ? Num(number) : null;

    private static ChatToolOutcome Ok(JsonObject result) => new(result.ToJsonString(Output), IsError: false);

    private static ChatToolOutcome Error(string code) =>
        new(new JsonObject { ["error"] = code }.ToJsonString(Output), IsError: true);
}
