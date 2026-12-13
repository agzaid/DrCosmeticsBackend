namespace LumaBeauty.Domain.Chat;

/// <summary>The customer's skin type, as the assistant's first question offers it.</summary>
public enum ChatSkinType
{
    Oily,
    Dry,
    Combination,
    Sensitive,
    Normal,
    NotSure
}

/// <summary>The customer's main concern, as the assistant's second question offers it.</summary>
public enum ChatConcern
{
    Acne,
    Dryness,
    DarkSpots,
    Sensitivity,
    FineLines,
    General
}

/// <summary>
/// The budget bucket a customer's answer falls into. A typed amount is placed in the band that contains it, a chosen
/// range is its own band, so the distribution reads the same whichever way the question was answered.
/// </summary>
public enum ChatBudgetBand
{
    Under200,
    From200To400,
    From400To700,
    From700To1000,
    Over1000
}

/// <summary>What a customer did with a product the assistant recommended.</summary>
public enum ChatEventType
{
    ProductClick,
    AddToCart
}

/// <summary>
/// The canonical, language-free value each answer is stored and exchanged as (<c>oily</c>, <c>dark_spots</c>,
/// <c>200_400</c>, ...). Nothing a customer typed or a language label is ever stored: only these codes, so a
/// distribution can be grouped in SQL and a new language cannot split a bucket.
/// </summary>
public static class ChatCodes
{
    public static readonly IReadOnlyList<ChatSkinType> SkinTypes = Enum.GetValues<ChatSkinType>();
    public static readonly IReadOnlyList<ChatConcern> Concerns = Enum.GetValues<ChatConcern>();
    public static readonly IReadOnlyList<ChatBudgetBand> BudgetBands = Enum.GetValues<ChatBudgetBand>();
    public static readonly IReadOnlyList<ChatEventType> EventTypes = Enum.GetValues<ChatEventType>();

    public static string ToCode(this ChatSkinType value) => value switch
    {
        ChatSkinType.Oily => "oily",
        ChatSkinType.Dry => "dry",
        ChatSkinType.Combination => "combination",
        ChatSkinType.Sensitive => "sensitive",
        ChatSkinType.Normal => "normal",
        ChatSkinType.NotSure => "not_sure",
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, null)
    };

    public static string ToCode(this ChatConcern value) => value switch
    {
        ChatConcern.Acne => "acne",
        ChatConcern.Dryness => "dryness",
        ChatConcern.DarkSpots => "dark_spots",
        ChatConcern.Sensitivity => "sensitivity",
        ChatConcern.FineLines => "fine_lines",
        ChatConcern.General => "general",
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, null)
    };

    public static string ToCode(this ChatBudgetBand value) => value switch
    {
        ChatBudgetBand.Under200 => "under_200",
        ChatBudgetBand.From200To400 => "200_400",
        ChatBudgetBand.From400To700 => "400_700",
        ChatBudgetBand.From700To1000 => "700_1000",
        ChatBudgetBand.Over1000 => "over_1000",
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, null)
    };

    public static string ToCode(this ChatEventType value) => value switch
    {
        ChatEventType.ProductClick => "product_click",
        ChatEventType.AddToCart => "add_to_cart",
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, null)
    };

    public static bool TryParseSkinType(string? code, out ChatSkinType value)
    {
        foreach (var candidate in SkinTypes)
        {
            if (string.Equals(candidate.ToCode(), code, StringComparison.Ordinal))
            {
                value = candidate;
                return true;
            }
        }

        value = default;
        return false;
    }

    public static bool TryParseConcern(string? code, out ChatConcern value)
    {
        foreach (var candidate in Concerns)
        {
            if (string.Equals(candidate.ToCode(), code, StringComparison.Ordinal))
            {
                value = candidate;
                return true;
            }
        }

        value = default;
        return false;
    }

    public static bool TryParseBudgetBand(string? code, out ChatBudgetBand value)
    {
        foreach (var candidate in BudgetBands)
        {
            if (string.Equals(candidate.ToCode(), code, StringComparison.Ordinal))
            {
                value = candidate;
                return true;
            }
        }

        value = default;
        return false;
    }

    public static bool TryParseEventType(string? code, out ChatEventType value)
    {
        foreach (var candidate in EventTypes)
        {
            if (string.Equals(candidate.ToCode(), code, StringComparison.Ordinal))
            {
                value = candidate;
                return true;
            }
        }

        value = default;
        return false;
    }

    // The strict forms, for reading a stored value back: a stored code is always one of ours, so anything else is a
    // corrupted row, and says so rather than becoming a default.
    public static ChatSkinType ParseSkinType(string code) =>
        TryParseSkinType(code, out var value) ? value : throw NotACode(code, nameof(ChatSkinType));

    public static ChatConcern ParseConcern(string code) =>
        TryParseConcern(code, out var value) ? value : throw NotACode(code, nameof(ChatConcern));

    public static ChatBudgetBand ParseBudgetBand(string code) =>
        TryParseBudgetBand(code, out var value) ? value : throw NotACode(code, nameof(ChatBudgetBand));

    public static ChatEventType ParseEventType(string code) =>
        TryParseEventType(code, out var value) ? value : throw NotACode(code, nameof(ChatEventType));

    private static FormatException NotACode(string code, string kind) => new($"'{code}' is not a {kind} code.");

    /// <summary>Every code of one kind, for the database's CHECK constraints (so the table can hold nothing else).</summary>
    public static string SqlList(IEnumerable<string> codes) => string.Join(", ", codes.Select(code => $"'{code}'"));
}

/// <summary>One predefined budget choice: the band, and its limits in Egyptian pounds (a null maximum is open-ended).</summary>
public sealed record ChatBudgetRange(ChatBudgetBand Band, decimal MinEgp, decimal? MaxEgp);

public static class ChatBudgetRanges
{
    /// <summary>The smallest and largest amount a customer may type. Anything outside is a typo, not a budget.</summary>
    public const decimal MinAmountEgp = 10m;

    public const decimal MaxAmountEgp = 100_000m;

    public static IReadOnlyList<ChatBudgetRange> All { get; } =
    [
        new(ChatBudgetBand.Under200, 0m, 200m),
        new(ChatBudgetBand.From200To400, 200m, 400m),
        new(ChatBudgetBand.From400To700, 400m, 700m),
        new(ChatBudgetBand.From700To1000, 700m, 1000m),
        new(ChatBudgetBand.Over1000, 1000m, null)
    ];

    public static ChatBudgetRange For(ChatBudgetBand band) => All.Single(range => range.Band == band);

    /// <summary>The band containing <paramref name="amountEgp"/>; a limit belongs to the band above it (200 is "200_400").</summary>
    public static ChatBudgetBand BandFor(decimal amountEgp)
    {
        foreach (var range in All)
        {
            if (range.MaxEgp is null || amountEgp < range.MaxEgp)
            {
                return range.Band;
            }
        }

        return ChatBudgetBand.Over1000;
    }
}
