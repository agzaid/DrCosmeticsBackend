namespace LumaBeauty.Domain.Files;

/// <summary>
/// What an uploaded file is for. It decides which folder the bytes live in and what they may contain: an image is
/// served to every visitor, a document only to a signed-in administrator.
/// </summary>
public enum FileKind
{
    Image,
    Document
}

/// <summary>
/// The record of one uploaded file. The bytes are on disk, in the folder the storage settings name for the file's
/// <see cref="Kind"/>; this row holds what is needed to find and describe them. It deliberately holds no path, so
/// moving the storage folder is a change to one setting and never a change to data.
/// </summary>
public sealed class StoredFile
{
    public Guid Id { get; set; }
    public FileKind Kind { get; set; }

    /// <summary>The name the person chose, kept to show and to name a download. It never addresses the file.</summary>
    public string OriginalName { get; set; } = string.Empty;

    /// <summary>The name on disk: the id without dashes plus the extension the content dictates.</summary>
    public string StoredName { get; set; } = string.Empty;

    /// <summary>What the content was recognised as, not what the client declared.</summary>
    public string ContentType { get; set; } = string.Empty;

    public long SizeBytes { get; set; }

    /// <summary>The signed-in account that uploaded it.</summary>
    public string? UploadedBy { get; set; }

    public DateTime UploadedAtUtc { get; set; }
}
