using System.Text;

namespace LumaBeauty.Application.Files;

/// <summary>What a client's file name becomes before it is stored as the name to show.</summary>
public static class FileNames
{
    public const int MaxLength = 255;

    private const string Fallback = "file";

    /// <summary>
    /// The name a person typed, made safe to keep and to show: any folder part (from either kind of separator) and every
    /// control character is dropped, and an over-long name is cut without losing its extension. A name with nothing
    /// left becomes <c>file</c>. The result is only ever shown or sent as a download name; it never addresses a file.
    /// </summary>
    public static string Clean(string? name)
    {
        var text = name ?? string.Empty;
        var folder = text.LastIndexOfAny(['/', '\\']);
        if (folder >= 0)
        {
            text = text[(folder + 1)..];
        }

        var builder = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            if (!char.IsControl(character))
            {
                builder.Append(character);
            }
        }

        var cleaned = builder.ToString().Trim();
        if (cleaned.Length > MaxLength)
        {
            cleaned = Shorten(cleaned);
        }

        return cleaned.Length == 0 ? Fallback : cleaned;
    }

    private static string Shorten(string name)
    {
        var dot = name.LastIndexOf('.');
        var extension = dot > 0 && name.Length - dot <= 16 ? name[dot..] : string.Empty;
        var stemLength = MaxLength - extension.Length;

        // Never cut a surrogate pair in half: the half would not encode.
        if (char.IsHighSurrogate(name[stemLength - 1]))
        {
            stemLength--;
        }

        return name[..stemLength] + extension;
    }
}
