using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace LumaBeauty.Infrastructure.PriceScraping;

/// <summary>
/// Turns the text a shop shows next to a product ("EGP82.00", "1.299,00 ج.م", "٢٥٫٥٠") into one amount.
/// Reading a wrong number silently is worse than reading none, so anything that is not clearly one price is refused.
/// </summary>
public static class PriceNumber
{
    private const decimal MaxPrice = 10_000_000m;
    private const int MaxDecimalDigits = 4;

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    // The ISO codes a shop in this market is likely to quote; any other three letters next to a number are more likely a word.
    private static readonly HashSet<string> IsoCodes = new(StringComparer.Ordinal)
    {
        "EGP", "USD", "EUR", "GBP", "SAR", "AED", "KWD", "QAR", "BHD", "OMR",
        "JOD", "LBP", "TRY", "CAD", "AUD", "CHF", "JPY", "CNY", "INR"
    };

    private const string CurrencyTokens =
        "EGP|USD|EUR|GBP|SAR|AED|KWD|QAR|BHD|OMR|JOD|LBP|TRY|CAD|AUD|CHF|JPY|CNY|INR|E£|£E|L\\.?E\\.?|ج\\.م|جنيه|€";

    // A currency counts only when it touches an amount (before or after, spaces allowed) and is not the tail or head of a
    // longer word: "THEGP 5" and "5 LEGO" are not currencies, "EGP82.00" and "82 LE" are.
    private static readonly Regex AdjacentCurrency = new(
        "(?:(?<![\\p{L}])(?<code>" + CurrencyTokens + ")\\s*(?=[0-9])|(?<=[0-9]\\s*)(?<code>" + CurrencyTokens + ")(?![\\p{L}]))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeout);

    // A currency symbol cut out of its own element (Amazon's ".a-price-symbol") has no amount beside it.
    private static readonly Regex StandaloneCurrency = new(
        "^\\s*(?<code>" + CurrencyTokens + ")\\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeout);

    /// <summary>
    /// One clear positive amount written as a person or a machine writes it, rounded to 2 decimals.
    /// Currency words and symbols around the amount are ignored, but a text with two numbers is never merged into one.
    /// </summary>
    public static bool TryParse(string? text, out decimal value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var normalised = Normalise(text, removeSpaces: true);
        if (!TryFindSingleToken(normalised, out var token))
        {
            return false;
        }

        if (!TryReadToken(token, out var amount))
        {
            return false;
        }

        amount = Math.Round(amount, 2, MidpointRounding.AwayFromZero);
        if (amount <= 0m || amount > MaxPrice)
        {
            return false;
        }

        value = amount;
        return true;
    }

    /// <summary>
    /// The currency written beside an amount ("EGP82.00", "82.00 EGP", "E£ 82"); null when none is stated.
    /// A bare "$", "£" or "¥" names several currencies, so it names none.
    /// </summary>
    public static string? CurrencyIn(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            var normalised = Normalise(text, removeSpaces: false);
            var match = AdjacentCurrency.Match(normalised);
            if (!match.Success)
            {
                match = StandaloneCurrency.Match(normalised);
            }

            return match.Success ? CurrencyOf(match.Groups["code"].Value) : null;
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
    }

    private static string CurrencyOf(string token)
    {
        var upper = token.ToUpperInvariant();
        if (IsoCodes.Contains(upper))
        {
            return upper;
        }

        return upper == "€" ? "EUR" : "EGP";
    }

    /// <summary>Latin digits and marks, and (when asked) no whitespace of any kind.</summary>
    private static string Normalise(string text, bool removeSpaces)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (removeSpaces && char.IsWhiteSpace(c))
            {
                continue;
            }

            builder.Append(c switch
            {
                >= '\u0660' and <= '\u0669' => (char)('0' + (c - '\u0660')),
                >= '\u06F0' and <= '\u06F9' => (char)('0' + (c - '\u06F0')),
                '\u066B' => '.',
                '\u066C' => ',',
                _ => c
            });
        }

        return builder.ToString();
    }

    private static bool IsDigit(char c) => c is >= '0' and <= '9';

    private static bool IsMinus(char c) =>
        c == '-' || c == '\u2212' || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.DashPunctuation;

    /// <summary>Finds the one run of digits and separators; false when there is none, several, or a minus sign.</summary>
    private static bool TryFindSingleToken(string text, out string token)
    {
        token = string.Empty;
        var start = -1;
        var end = -1;

        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (IsMinus(c))
            {
                return false;
            }

            if (!IsDigit(c))
            {
                i++;
                continue;
            }

            if (start >= 0)
            {
                return false;
            }

            start = i;
            while (i < text.Length && (IsDigit(text[i]) || text[i] == '.' || text[i] == ','))
            {
                i++;
            }

            end = i;
        }

        if (start < 0)
        {
            return false;
        }

        // A separator right before the digits (".50") is a missing integer part, not a price of 50, unless it is
        // the closing dot of an Egyptian pound abbreviation ("L.E. 82.50", "ج.م. 82").
        if (start > 0 && (text[start - 1] == '.' || text[start - 1] == ','))
        {
            var before = text.AsSpan(0, start - 1);
            var abbreviation = text[start - 1] == '.'
                && (before.EndsWith("L.E", StringComparison.OrdinalIgnoreCase) || before.EndsWith("ج.م", StringComparison.Ordinal));
            if (!abbreviation)
            {
                return false;
            }
        }

        // Sentence punctuation after the amount ("EGP 82.00.") is not part of it.
        token = text[start..end].TrimEnd('.', ',');
        return token.Length > 0;
    }

    /// <summary>Reads one token of digits, '.' and ',' that starts and ends with a digit.</summary>
    private static bool TryReadToken(string token, out decimal amount)
    {
        amount = 0;
        var lastDot = token.LastIndexOf('.');
        var lastComma = token.LastIndexOf(',');

        char? decimalMark = null;
        char? thousandsMark = null;

        if (lastDot >= 0 && lastComma >= 0)
        {
            // Whichever comes last is the decimal mark; "1,299.00" and "1.299,00" are the same amount.
            decimalMark = lastDot > lastComma ? '.' : ',';
            thousandsMark = decimalMark == '.' ? ',' : '.';
        }
        else if (lastDot >= 0)
        {
            if (token.IndexOf('.') == lastDot)
            {
                decimalMark = '.';
            }
            else
            {
                thousandsMark = '.';
            }
        }
        else if (lastComma >= 0)
        {
            if (token.IndexOf(',') != lastComma)
            {
                thousandsMark = ',';
            }
            else
            {
                // "1,299" is a thousand, "12,50" is twelve and a half; anything else is not a price.
                var after = token.Length - lastComma - 1;
                if (after == 3)
                {
                    thousandsMark = ',';
                }
                else if (after is 1 or 2)
                {
                    decimalMark = ',';
                }
                else
                {
                    return false;
                }
            }
        }

        var integerPart = token;
        var fraction = string.Empty;
        if (decimalMark is { } mark)
        {
            var at = token.LastIndexOf(mark);
            integerPart = token[..at];
            fraction = token[(at + 1)..];
            if (fraction.Length is 0 or > MaxDecimalDigits)
            {
                return false;
            }
        }

        string integerDigits;
        if (thousandsMark is { } thousands)
        {
            if (integerPart.Contains(decimalMark ?? '\0'))
            {
                return false;
            }

            var groups = integerPart.Split(thousands);
            if (groups[0].Length == 0)
            {
                return false;
            }

            for (var g = 1; g < groups.Length; g++)
            {
                if (groups[g].Length != 3)
                {
                    return false;
                }
            }

            integerDigits = string.Concat(groups);
        }
        else
        {
            integerDigits = integerPart;
        }

        var canonical = fraction.Length == 0 ? integerDigits : integerDigits + "." + fraction;
        return decimal.TryParse(canonical, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount);
    }
}
