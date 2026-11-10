using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace LumaBeauty.Application.Administration;

/// <summary>What happened when a brand or category was asked to be deleted.</summary>
public enum ReferenceDeleteOutcome
{
    Deleted,
    NotFound,

    /// <summary>Products still use it; nothing was deleted.</summary>
    InUse
}

/// <summary>Rules shared by the brand and category use cases: how typed text is tidied, how links are checked.</summary>
internal static partial class ReferenceDataRules
{
    /// <summary>The storefront treats this value as "no filter", so no brand or category may be called it.</summary>
    public const string ReservedId = "all";

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhiteSpaceRun();

    /// <summary>Trims the text and turns every run of white space (including line breaks) into one space.</summary>
    public static string Tidy(string? text) => WhiteSpaceRun().Replace((text ?? string.Empty).Trim(), " ");

    /// <summary>
    /// An image reference is either a path on this site (an upload: <c>/media/...</c>) or a full http(s) address.
    /// Anything else (javascript:, data:, protocol-relative, relative paths without a leading slash) is refused.
    /// </summary>
    public static bool IsImageReference(string url)
    {
        if (url.Length == 0 || url.Any(char.IsWhiteSpace))
        {
            return false;
        }

        if (url[0] == '/')
        {
            return url.Length > 1 && url[1] != '/' && url[1] != '\\';
        }

        return Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            && !string.IsNullOrEmpty(uri.Host);
    }

    /// <summary>
    /// A lower-case ASCII slug: accents are dropped ("Crème" becomes "creme"), every other run of characters becomes
    /// one dash. A name with nothing usable in it (Arabic only, for example) gives <paramref name="fallback"/>.
    /// </summary>
    public static string Slugify(string text, int maxLength, string fallback)
    {
        var slug = new StringBuilder();
        var pendingDash = false;

        foreach (var ch in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            var lower = char.ToLowerInvariant(ch);
            if (lower is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                if (pendingDash && slug.Length > 0)
                {
                    slug.Append('-');
                }

                pendingDash = false;
                slug.Append(lower);
            }
            else
            {
                pendingDash = true;
            }
        }

        var result = slug.Length > maxLength ? slug.ToString(0, maxLength).TrimEnd('-') : slug.ToString();
        return result.Length == 0 ? fallback : result;
    }
}
