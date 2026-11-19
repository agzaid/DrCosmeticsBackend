using LumaBeauty.Domain.Files;

namespace LumaBeauty.Application.Files;

/// <summary>One format a <see cref="FilePolicy"/> accepts, and how its bytes are recognised.</summary>
public sealed class FileType
{
    private readonly Func<ReadOnlyMemory<byte>, bool> _matches;

    /// <param name="extension">The extension the file is stored under, for example <c>.png</c>.</param>
    /// <param name="contentType">What the file is served as.</param>
    /// <param name="matches">Whether a file's bytes are this format.</param>
    /// <param name="declaredAs">The types a client may call this format when it uploads it.</param>
    /// <param name="declaredDecides">
    /// For formats whose bytes cannot tell them apart (a CSV is also plain text): the declared type picks between
    /// them, so a file only counts as this format when it was declared as one of <paramref name="declaredAs"/>.
    /// </param>
    public FileType(
        string extension,
        string contentType,
        Func<ReadOnlyMemory<byte>, bool> matches,
        IReadOnlyList<string> declaredAs,
        bool declaredDecides = false)
    {
        Extension = extension;
        ContentType = contentType;
        DeclaredAs = declaredAs;
        DeclaredDecides = declaredDecides;
        _matches = matches;
    }

    public string Extension { get; }
    public string ContentType { get; }
    public IReadOnlyList<string> DeclaredAs { get; }
    public bool DeclaredDecides { get; }

    public bool Matches(ReadOnlyMemory<byte> content) => _matches(content);

    /// <summary>Whether a declared type (parameters such as <c>; charset=utf-8</c> ignored) is one this format answers to.</summary>
    public bool IsDeclaredAs(string? declaredContentType)
    {
        var name = MediaTypeName(declaredContentType);
        return name.Length > 0 && DeclaredAs.Contains(name, StringComparer.OrdinalIgnoreCase);
    }

    internal static string MediaTypeName(string? contentType)
    {
        var text = contentType ?? string.Empty;
        var end = text.IndexOf(';');
        return (end < 0 ? text : text[..end]).Trim();
    }
}

/// <summary>The formats the application accepts, defined once so a policy and its tests name the same instances.</summary>
public static class FileTypes
{
    public static readonly FileType Jpeg = new(".jpg", "image/jpeg", FileSignatures.IsJpeg, ["image/jpeg"]);
    public static readonly FileType Png = new(".png", "image/png", FileSignatures.IsPng, ["image/png"]);
    public static readonly FileType Webp = new(".webp", "image/webp", FileSignatures.IsWebp, ["image/webp"]);

    public static readonly FileType Pdf = new(".pdf", "application/pdf", FileSignatures.IsPdf, ["application/pdf"]);

    public static readonly FileType Docx = new(
        ".docx",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        FileSignatures.IsDocx,
        ["application/vnd.openxmlformats-officedocument.wordprocessingml.document"]);

    public static readonly FileType Xlsx = new(
        ".xlsx",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        FileSignatures.IsXlsx,
        ["application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"]);

    /// <remarks>
    /// Windows declares a CSV file as <c>application/vnd.ms-excel</c>, so a browser there sends that. A real legacy
    /// <c>.xls</c> declares it too, but is binary and never passes <see cref="FileSignatures.IsText"/>.
    /// </remarks>
    public static readonly FileType Csv = new(
        ".csv",
        "text/csv",
        FileSignatures.IsText,
        ["text/csv", "application/csv", "application/vnd.ms-excel"],
        declaredDecides: true);

    public static readonly FileType Txt = new(
        ".txt", "text/plain", FileSignatures.IsText, ["text/plain"], declaredDecides: true);
}

/// <summary>
/// What a kind of file may be: how big and which formats. The rules are code, not settings: they are part of what the
/// application promises, and the one thing an operator moves is where the files live.
/// </summary>
public sealed class FilePolicy
{
    /// <summary>Pictures for the storefront. JPEG, PNG and WebP only: an SVG can carry script.</summary>
    public static readonly FilePolicy Images = new(
        FileKind.Image, maxMegabytes: 5, [FileTypes.Jpeg, FileTypes.Png, FileTypes.Webp]);

    /// <summary>
    /// Office and text documents. Eight megabytes, not ten, because the request as a whole (the multipart framing
    /// included) is capped at ten by Kestrel and IIS, and a limit the transport would refuse first is no limit.
    /// </summary>
    public static readonly FilePolicy Documents = new(
        FileKind.Document,
        maxMegabytes: 8,
        [FileTypes.Pdf, FileTypes.Docx, FileTypes.Xlsx, FileTypes.Csv, FileTypes.Txt]);

    private FilePolicy(FileKind kind, int maxMegabytes, IReadOnlyList<FileType> types)
    {
        Kind = kind;
        MaxMegabytes = maxMegabytes;
        Types = types;
    }

    public FileKind Kind { get; }
    public int MaxMegabytes { get; }
    public long MaxBytes => MaxMegabytes * 1024L * 1024L;
    public IReadOnlyList<FileType> Types { get; }

    public static FilePolicy For(FileKind kind) => kind switch
    {
        FileKind.Image => Images,
        FileKind.Document => Documents,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown kind of file.")
    };

    /// <summary>Whether a declared type is one any accepted format answers to. Cheap, so it runs before a byte is read.</summary>
    public bool IsDeclaredAcceptable(string? declaredContentType) =>
        Types.Any(type => type.IsDeclaredAs(declaredContentType));

    /// <summary>
    /// The format the bytes are, or <see langword="null"/> when they are none this policy accepts. The bytes decide;
    /// the declared type only has to be an acceptable one (a PNG sent as <c>image/webp</c> is stored as the PNG it
    /// is), except between formats the bytes cannot tell apart.
    /// </summary>
    public FileType? Identify(ReadOnlyMemory<byte> content, string? declaredContentType)
    {
        foreach (var type in Types)
        {
            if (type.DeclaredDecides && !type.IsDeclaredAs(declaredContentType))
            {
                continue;
            }

            if (type.Matches(content))
            {
                return type;
            }
        }

        return null;
    }
}
