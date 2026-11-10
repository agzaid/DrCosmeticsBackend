using System.Net;
using System.Text.RegularExpressions;

namespace LumaBeauty.IntegrationTests;

/// <summary>What the brand and category page tests share: reading a page the way a person would, and a real image to upload.</summary>
internal static class AdminReferenceDataTestSupport
{
    /// <summary>A real 1x1 PNG.</summary>
    public static readonly byte[] TinyPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    /// <summary>The (decoded) message the page shows beside the field called <paramref name="field"/>, or null when it shows none.</summary>
    public static string? MessageBeside(string html, string field)
    {
        var match = Regex.Match(
            html,
            $"data-valmsg-for=\"{Regex.Escape(field)}\"[^>]*>(?<message>.*?)</span>",
            RegexOptions.Singleline);
        if (!match.Success)
        {
            return null;
        }

        var text = WebUtility.HtmlDecode(match.Groups["message"].Value).Trim();
        return text.Length == 0 ? null : text;
    }

    /// <summary>The page's text with its HTML entities decoded, for looking for a message that contains quotes.</summary>
    public static string Decoded(string html) => WebUtility.HtmlDecode(html);

    /// <summary>A name made only of Arabic letters, so nothing in it can become part of an ASCII slug.</summary>
    public static string ArabicOnlyName() =>
        new(Guid.NewGuid().ToByteArray().Select(value => (char)('\u0627' + (value % 28))).ToArray());
}
