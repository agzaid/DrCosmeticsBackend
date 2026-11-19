using LumaBeauty.Application.Files;
using LumaBeauty.Domain.Files;
using Microsoft.Extensions.Logging;

namespace LumaBeauty.Infrastructure.Storage;

/// <summary>Keeps uploaded files in folders on the machine's disk, the folders <see cref="FileStorageOptions"/> names.</summary>
public sealed class LocalFileStorage : IFileStorage
{
    private readonly FileStorageOptions _options;
    private readonly ILogger<LocalFileStorage> _logger;

    public LocalFileStorage(FileStorageOptions options, ILogger<LocalFileStorage> logger)
    {
        _options = options;
        _logger = logger;
    }

    public async Task SaveAsync(
        FileKind kind,
        string storedName,
        ReadOnlyMemory<byte> content,
        CancellationToken cancellationToken = default)
    {
        var folder = _options.FolderFor(kind);
        Directory.CreateDirectory(folder);

        var path = PathOf(folder, storedName);

        // Written beside its final name and moved into place, so a reader (the static-file middleware serving an
        // image) never sees half a file, and a crash leaves a .tmp file nobody will ever be told about.
        var partial = path + ".tmp";
        try
        {
            await using (var stream = new FileStream(
                partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 4096, FileOptions.Asynchronous))
            {
                await stream.WriteAsync(content, cancellationToken);
            }

            File.Move(partial, path, overwrite: false);
        }
        catch
        {
            TryDelete(partial);
            throw;
        }
    }

    public Stream? OpenRead(FileKind kind, string storedName)
    {
        var path = PathOf(_options.FolderFor(kind), storedName);
        try
        {
            return new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            // A record with no file: the folder was moved without the files, or the files were deleted by hand.
            _logger.LogWarning(
                "The {Kind} {StoredName} is recorded but is not in {Folder}.", kind, storedName, _options.FolderFor(kind));
            return null;
        }
    }

    public void Delete(FileKind kind, string storedName) => TryDelete(PathOf(_options.FolderFor(kind), storedName));

    public string? PublicUrl(FileKind kind, string storedName) =>
        kind == FileKind.Image ? $"{_options.PublicBasePath}/{storedName}" : null;

    /// <summary>
    /// Names are made by the application and read back from its database, so a separator in one can only mean a defect
    /// or tampering, and is refused rather than followed out of the folder.
    /// </summary>
    private static string PathOf(string folder, string storedName)
    {
        if (storedName.Length == 0 || storedName != Path.GetFileName(storedName))
        {
            throw new ArgumentException("A stored name is a file name, not a path.", nameof(storedName));
        }

        return Path.Combine(folder, storedName);
    }

    private void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Nothing more can be done, and this runs while another failure is already propagating.
            _logger.LogWarning(exception, "Could not delete {Path}; it is left on disk.", path);
        }
    }
}
