using LumaBeauty.Domain.Files;

namespace LumaBeauty.Application.Files;

/// <summary>What a caller is told about a stored file: the answer to an upload, and one row of the library.</summary>
/// <param name="FileName">The name the person uploaded it under, not the name on disk.</param>
/// <param name="PublicUrl">
/// Where a browser can load the file without signing in (an image); <see langword="null"/> for a kind that is only
/// handed out through the API (a document), whose address the API itself knows.
/// </param>
public sealed record StoredFileDto(
    Guid Id,
    FileKind Kind,
    string FileName,
    string ContentType,
    long SizeBytes,
    string? PublicUrl,
    DateTime UploadedAtUtc);

/// <summary>Which files the library is asked for. <paramref name="Kind"/> null means both kinds.</summary>
public sealed record StoredFileSearchRequest(FileKind? Kind, string? Search, int Page, int PageSize);

/// <summary>One stored file as the database holds it, before the storage says where it can be loaded from.</summary>
public sealed record StoredFileRow(
    Guid Id,
    FileKind Kind,
    string OriginalName,
    string StoredName,
    string ContentType,
    long SizeBytes,
    DateTime UploadedAtUtc);

/// <summary>One page of stored files and how many there are in total.</summary>
public sealed record StoredFilePage(IReadOnlyList<StoredFileRow> Rows, int Total);

/// <summary>One page of the file library, as a caller sees it.</summary>
public sealed record PagedStoredFilesDto(
    IReadOnlyList<StoredFileDto> Items,
    int Page,
    int PageSize,
    int Total);

/// <summary>
/// A stored file opened for sending. The caller owns <paramref name="Content"/> and must dispose it; handing it to the
/// framework's file result does that once the response is written.
/// </summary>
public sealed record FileDownloadDto(Stream Content, string FileName, string ContentType, long Length);

/// <summary>
/// Where the bytes of uploaded files live. The folder for each <see cref="FileKind"/> is the implementation's
/// business (it comes from the storage settings), so nothing above this interface ever sees a path.
/// </summary>
public interface IFileStorage
{
    /// <summary>
    /// Writes the content under <paramref name="storedName"/> in the folder for <paramref name="kind"/>. The file
    /// appears whole or not at all, and an existing file of that name is never replaced.
    /// </summary>
    Task SaveAsync(
        FileKind kind,
        string storedName,
        ReadOnlyMemory<byte> content,
        CancellationToken cancellationToken = default);

    /// <summary>Opens the file for reading, or <see langword="null"/> when it is not on disk.</summary>
    Stream? OpenRead(FileKind kind, string storedName);

    /// <summary>
    /// Removes a file. It takes back a save whose database record could not be written, so a file that is already
    /// gone is not an error and a failure to delete is reported by logging, never by throwing over the real failure.
    /// </summary>
    void Delete(FileKind kind, string storedName);

    /// <summary>
    /// The address a browser loads the file from without signing in, or <see langword="null"/> when files of this kind
    /// are not served publicly.
    /// </summary>
    string? PublicUrl(FileKind kind, string storedName);
}

/// <summary>The records of uploaded files (the <c>document</c> schema). Handlers stage a record and save once.</summary>
public interface IStoredFileRepository
{
    void Add(StoredFile file);

    Task<StoredFile?> FindAsync(Guid id, CancellationToken cancellationToken = default);
}

/// <summary>Reads the library listing. Separate from the repository: it never loads an entity, it answers a page.</summary>
public interface IStoredFileReadQueries
{
    /// <summary>Newest first, filtered by kind and by a word in the uploaded name.</summary>
    Task<StoredFilePage> SearchAsync(StoredFileSearchRequest request, CancellationToken cancellationToken = default);
}
