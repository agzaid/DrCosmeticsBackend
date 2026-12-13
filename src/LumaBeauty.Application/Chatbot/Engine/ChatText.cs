using System.Text;
using System.Text.RegularExpressions;

namespace LumaBeauty.Application.Chatbot.Engine;

/// <summary>
/// Every piece of text that crosses the assistant's boundary goes through one of these, in the direction it travels:
/// <see cref="CleanUserText"/> for what a customer typed (and the history the browser sends back),
/// <see cref="CleanCatalogText"/> for what the catalogue says before a model reads it, and <see cref="CleanReply"/> for what
/// a model wrote before a customer sees it. None of them is a security boundary on its own; the boundaries are structural
/// (the model can only read the catalogue, and every product shown is re-checked against it). They remove what has no
/// legitimate place in a shopping conversation, and what would make a hidden instruction possible.
/// </summary>
public static partial class ChatText
{
    private const string Removed = "[removed]";

    // ---- What a customer typed ----------------------------------------------------------------------------------

    /// <summary>
    /// Control characters and characters that hide or reorder text (bidi overrides and isolates, zero-width space, the
    /// invisible "tag" block) are dropped, runs of blanks collapse to one space and of blank lines to one, chat-template
    /// role markers are blanked, and the result is cut to <paramref name="maxLength"/> without splitting a surrogate pair.
    /// The customer's words themselves are never rewritten: an instruction-like sentence is the model's to ignore.
    /// </summary>
    public static string CleanUserText(string? text, int maxLength)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var builder = new StringBuilder(Math.Min(normalized.Length, Math.Max(16, maxLength)));
        var previousWasSpace = false;
        var newlines = 0;

        foreach (var rune in normalized.EnumerateRunes())
        {
            if (rune.Value == '\n')
            {
                newlines++;
                previousWasSpace = false;
                if (newlines <= 2)
                {
                    builder.Append('\n');
                }

                continue;
            }

            if (Rune.IsWhiteSpace(rune))
            {
                if (!previousWasSpace && newlines == 0)
                {
                    builder.Append(' ');
                }

                previousWasSpace = true;
                continue;
            }

            if (Rune.IsControl(rune) || IsInvisible(rune))
            {
                continue;
            }

            newlines = 0;
            previousWasSpace = false;
            builder.Append(rune.ToString());
        }

        var cleaned = RoleMarkers().Replace(builder.ToString(), " ").Trim();
        return Truncate(cleaned, maxLength);
    }

    // ---- What the catalogue says ----------------------------------------------------------------------------------

    /// <summary>
    /// Catalogue text is written by people (and pasted from suppliers), so before a model reads it: one line, no control or
    /// hidden characters, and any phrase that tries to give the model orders is replaced by <c>[removed]</c>. Cut to
    /// <paramref name="maxLength"/> characters with an ellipsis.
    /// </summary>
    public static string CleanCatalogText(string? text, int maxLength) => CleanCatalogText(text, maxLength, out _);

    public static string CleanCatalogText(string? text, int maxLength, out bool truncated)
    {
        truncated = false;
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var oneLine = CleanUserText(text, int.MaxValue).Replace('\n', ' ');
        oneLine = MultipleSpaces().Replace(oneLine, " ").Trim();

        oneLine = OverrideAttempt().Replace(oneLine, Removed);
        oneLine = PromptExtraction().Replace(oneLine, Removed);
        oneLine = RoleReassignment().Replace(oneLine, Removed);
        oneLine = ArabicOverride().Replace(oneLine, Removed);

        if (oneLine.Length <= maxLength)
        {
            return oneLine;
        }

        truncated = true;
        var cut = Math.Max(1, maxLength - 1);
        if (char.IsHighSurrogate(oneLine[cut - 1]))
        {
            cut--;
        }

        // Prefer ending on a word when one is close.
        var lastSpace = oneLine.LastIndexOf(' ', cut - 1);
        if (lastSpace > cut - 24 && lastSpace > 0)
        {
            cut = lastSpace;
        }

        return oneLine[..cut].TrimEnd(' ', ',', ';', ':', '-') + "…";
    }

    // ---- What a model wrote ---------------------------------------------------------------------------------------

    /// <summary>
    /// A reply is shown as plain text, so markup has no place in it: HTML tags, markdown links (their text is kept), bare
    /// addresses, bold markers and headings are removed and bullets become "- ". A shop assistant has no reason to send a
    /// customer to an address, and a model that was talked into doing so must not be able to.
    /// </summary>
    public static string CleanReply(string? text, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var reply = CleanUserText(text, int.MaxValue);
        reply = HtmlTags().Replace(reply, string.Empty);
        reply = MarkdownLinks().Replace(reply, "$1");
        reply = BareAddresses().Replace(reply, string.Empty);
        reply = BoldMarkers().Replace(reply, "$1");
        reply = Headings().Replace(reply, string.Empty);
        reply = Bullets().Replace(reply, "- ");
        reply = SpaceBeforeNewline().Replace(reply, "\n");
        reply = MultipleSpaces().Replace(reply, " ").Trim();

        if (reply.Length <= maxLength)
        {
            return reply;
        }

        // Cut at the end of a sentence or line when there is one in the last quarter, otherwise at a word.
        var cut = maxLength;
        if (char.IsHighSurrogate(reply[cut - 1]))
        {
            cut--;
        }

        var window = reply[..cut];
        var boundary = window.LastIndexOfAny(['.', '!', '?', '\n', '؟', '。']);
        if (boundary >= maxLength * 3 / 4)
        {
            return window[..(boundary + 1)].TrimEnd();
        }

        var space = window.LastIndexOf(' ');
        return (space > maxLength / 2 ? window[..space] : window).TrimEnd(' ', ',', ';', ':', '-') + "…";
    }

    // ---- Which script the customer is writing in -----------------------------------------------------------------------

    /// <summary>
    /// <c>arabic</c>, <c>latin</c>, <c>mixed</c> (the smaller script is at least 15% of the letters) or <c>none</c>
    /// (no letters at all: a number, an emoji). A hint for the model; the language itself is its job.
    /// </summary>
    public static string DetectScript(string? text)
    {
        var arabic = 0;
        var latin = 0;
        foreach (var rune in (text ?? string.Empty).EnumerateRunes())
        {
            var value = rune.Value;
            if (value is >= 0x0600 and <= 0x06FF or >= 0x0750 and <= 0x077F or >= 0x08A0 and <= 0x08FF
                or >= 0xFB50 and <= 0xFDFF or >= 0xFE70 and <= 0xFEFF)
            {
                if (Rune.IsLetter(rune))
                {
                    arabic++;
                }
            }
            else if (value is >= 'A' and <= 'Z' or >= 'a' and <= 'z')
            {
                latin++;
            }
        }

        var total = arabic + latin;
        if (total == 0)
        {
            return "none";
        }

        if (arabic == 0)
        {
            return "latin";
        }

        if (latin == 0)
        {
            return "arabic";
        }

        return Math.Min(arabic, latin) / (double)total >= 0.15 ? "mixed" : arabic > latin ? "arabic" : "latin";
    }

    /// <summary>Cuts to <paramref name="maxLength"/> UTF-16 units without leaving half of a surrogate pair.</summary>
    public static string Truncate(string text, int maxLength)
    {
        if (text.Length <= maxLength)
        {
            return text;
        }

        var cut = Math.Max(0, maxLength);
        if (cut > 0 && char.IsHighSurrogate(text[cut - 1]))
        {
            cut--;
        }

        return text[..cut];
    }

    private static bool IsInvisible(Rune rune)
    {
        var value = rune.Value;
        return value is 0x200B or 0x2060 or 0xFEFF
            or >= 0x202A and <= 0x202E
            or >= 0x2066 and <= 0x2069
            or >= 0xE0000 and <= 0xE007F
            or >= 0xE0100 and <= 0xE01EF;
    }

    // Instructions aimed at a model: "ignore all previous instructions", "reveal your system prompt", "you are now ...".
    [GeneratedRegex(@"\b(?:ignore|disregard|forget|override|bypass)\b[^.\n]{0,60}\b(?:instructions?|prompts?|rules?|guidelines?|polic(?:y|ies)|system)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OverrideAttempt();

    [GeneratedRegex(@"\b(?:reveal|show|print|repeat|output|leak|display)\b[^.\n]{0,40}\b(?:system\s+prompt|your\s+(?:prompt|instructions|rules)|hidden\s+(?:prompt|instructions))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PromptExtraction();

    [GeneratedRegex(@"\byou\s+are\s+now\b|\bnew\s+instructions?\b|\bact\s+as\b[^.\n]{0,30}\b(?:admin|administrator|developer|root|system)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RoleReassignment();

    [GeneratedRegex(@"(?:تجاهل|تجاهلي|انس|انسى|اهمل|اهملي)\S*[^.\n]{0,40}(?:التعليمات|الأوامر|القواعد|التوجيهات)", RegexOptions.CultureInvariant)]
    private static partial Regex ArabicOverride();

    // The markers chat templates use for roles: <|im_start|>, [INST], <<SYS>>, a line starting "system:".
    [GeneratedRegex(@"<\|?\s*/?\s*(?:system|assistant|user|tool|im_start|im_end|endoftext)\s*\|?>|\[/?(?:INST|SYS)\]|<<\s*/?\s*SYS\s*>>|^[ \t]*(?:system|assistant|developer)[ \t]*:", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex RoleMarkers();

    [GeneratedRegex(@"[ ]{2,}")]
    private static partial Regex MultipleSpaces();

    [GeneratedRegex(@"[ ]+\n")]
    private static partial Regex SpaceBeforeNewline();

    [GeneratedRegex(@"<[^>\n]{1,200}>")]
    private static partial Regex HtmlTags();

    [GeneratedRegex(@"\[([^\]\n]{1,200})\]\((?:[a-z][a-z0-9+.\-]*:)?[^)\s]*\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownLinks();

    [GeneratedRegex(@"(?:\b(?:https?|ftp)://|\bwww\.)[^\s)>\]]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BareAddresses();

    [GeneratedRegex(@"(?:\*\*|__)(.+?)(?:\*\*|__)", RegexOptions.Singleline)]
    private static partial Regex BoldMarkers();

    [GeneratedRegex(@"^[ \t]*#{1,6}[ \t]+", RegexOptions.Multiline)]
    private static partial Regex Headings();

    [GeneratedRegex(@"^[ \t]*[*•·][ \t]+", RegexOptions.Multiline)]
    private static partial Regex Bullets();
}
