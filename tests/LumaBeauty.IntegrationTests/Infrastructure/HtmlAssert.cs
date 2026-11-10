using System.Text.RegularExpressions;

namespace LumaBeauty.IntegrationTests.Infrastructure;

/// <summary>Checks on rendered administration HTML that hold for every page of the area.</summary>
public static partial class HtmlAssert
{
    [GeneratedRegex("<script\\b(?<attributes>[^>]*)>", RegexOptions.IgnoreCase)]
    private static partial Regex ScriptTag();

    [GeneratedRegex("<[a-z][^>]*\\son[a-z]+\\s*=", RegexOptions.IgnoreCase)]
    private static partial Regex InlineEventHandler();

    [GeneratedRegex("\\s(?:href|src|action|formaction)\\s*=\\s*[\"']?\\s*javascript:", RegexOptions.IgnoreCase)]
    private static partial Regex JavascriptUrl();

    [GeneratedRegex("<(?:script|link)\\b[^>]*\\s(?:src|href)\\s*=\\s*[\"']?(?:https?:)?//", RegexOptions.IgnoreCase)]
    private static partial Regex ExternalCodeOrStyle();

    /// <summary>
    /// The host's Content-Security-Policy allows scripts only from its own origin, and only in production-like
    /// environments (Development sends none), so a page that works on a developer's machine can render dead in
    /// production. This is the check that catches that without a browser: no inline script, no inline event handler
    /// attribute, no javascript: URL, and no script or stylesheet from another origin.
    /// </summary>
    public static void CspClean(string html, string page)
    {
        foreach (Match script in ScriptTag().Matches(html))
        {
            Assert.True(
                Regex.IsMatch(script.Groups["attributes"].Value, "\\ssrc\\s*=", RegexOptions.IgnoreCase),
                $"{page} contains an inline <script>, which the Content-Security-Policy blocks: {script.Value}");
        }

        Assert.False(
            InlineEventHandler().IsMatch(html),
            $"{page} contains an inline event handler attribute (onclick=...), which the Content-Security-Policy blocks: "
            + InlineEventHandler().Match(html).Value);
        Assert.False(JavascriptUrl().IsMatch(html), $"{page} contains a javascript: URL, which the Content-Security-Policy blocks.");
        Assert.False(
            ExternalCodeOrStyle().IsMatch(html),
            $"{page} loads a script or stylesheet from another origin: " + ExternalCodeOrStyle().Match(html).Value);
    }
}
