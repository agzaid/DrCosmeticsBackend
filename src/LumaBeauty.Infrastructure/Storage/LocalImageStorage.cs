using LumaBeauty.Application.Common;

namespace LumaBeauty.Infrastructure.Storage;

public sealed record ImageStorageOptions(string RootPath, string PublicBasePath = "/media");

public sealed class LocalImageStorage : IImageStorage
{
    public const long MaxBytes = 5 * 1024 * 1024;

    private readonly ImageStorageOptions _options;

    public LocalImageStorage(ImageStorageOptions options) => _options = options;

    public async Task<Result<string>> SaveAsync(
        Stream content, string contentType, CancellationToken cancellationToken = default)
    {
        // Read at most one byte past the cap so an oversized body is rejected without buffering all of it.
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await content.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxBytes)
            {
                return Rejected("The image must be 5 MB or smaller.");
            }

            buffer.Write(chunk, 0, read);
        }

        var bytes = buffer.ToArray();
        if (bytes.Length == 0)
        {
            return Rejected("Choose an image to upload");
        }

        var extension = DetectExtension(bytes);
        if (extension is null)
        {
            return Rejected("Upload a JPEG, PNG or WebP image");
        }

        Directory.CreateDirectory(_options.RootPath);

        // Server-generated name; the client filename is never trusted or reused.
        var fileName = $"{Guid.NewGuid():N}{extension}";
        var fullPath = Path.Combine(_options.RootPath, fileName);

        await File.WriteAllBytesAsync(fullPath, bytes, cancellationToken);

        return Result<string>.Ok($"{_options.PublicBasePath.TrimEnd('/')}/{fileName}");
    }

    private static Result<string> Rejected(string message) =>
        Result<string>.Fail(AppError.Validation(
            new Dictionary<string, string[]> { ["file"] = new[] { message } },
            message));

    /// <summary>Magic-byte sniffing; a renamed non-image is rejected whatever its declared type.</summary>
    private static string? DetectExtension(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            return ".jpg";
        }

        if (bytes.Length >= 8
            && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47
            && bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
        {
            return ".png";
        }

        if (bytes.Length >= 12
            && bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F'
            && bytes[8] == 'W' && bytes[9] == 'E' && bytes[10] == 'B' && bytes[11] == 'P')
        {
            return ".webp";
        }

        return null;
    }
}
