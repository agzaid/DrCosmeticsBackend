using LumaBeauty.Domain.Files;
using Microsoft.Extensions.Configuration;

namespace LumaBeauty.Infrastructure.Storage;

/// <summary>
/// Where uploaded files live. It is read from the <c>FileStorage</c> section of appsettings, which is the one place
/// to change it:
/// <code>
/// "FileStorage": {
///   "RootPath": "D:\\Programming\\luma-beauty",   // the folder that holds the two below
///   "ImagesFolder": "images",                       // RootPath\images, served at PublicBasePath
///   "DocumentsFolder": "documents",                 // RootPath\documents, handed out only through the API
///   "PublicBasePath": "/media"
/// }
/// </code>
/// A file's record in the database holds no path, only its kind and its name, so moving the folder is moving the
/// files and changing <c>RootPath</c>; no row is touched.
/// </summary>
public sealed record FileStorageOptions(
    string RootPath,
    string ImagesFolder,
    string DocumentsFolder,
    string PublicBasePath)
{
    public const string SectionName = "FileStorage";
    public const string DefaultImagesFolder = "images";
    public const string DefaultDocumentsFolder = "documents";
    public const string DefaultPublicBasePath = "/media";

    public string ImagesPath => Path.Combine(RootPath, ImagesFolder);

    public string DocumentsPath => Path.Combine(RootPath, DocumentsFolder);

    public string FolderFor(FileKind kind) => kind switch
    {
        FileKind.Image => ImagesPath,
        FileKind.Document => DocumentsPath,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown kind of file.")
    };

    /// <summary>
    /// Reads and checks the settings. A blank <c>RootPath</c> means <c>App_Data</c> under the application, which is
    /// fine for development and refused outside it (the host's production checks require an absolute path, because a
    /// redeploy replaces the application folder); a relative one is taken from the application folder too. A setting
    /// that cannot work stops the host at startup with the name of the setting, not at the first upload.
    /// </summary>
    public static FileStorageOptions FromConfiguration(IConfiguration configuration, string contentRoot)
    {
        var section = configuration.GetSection(SectionName);

        var root = section["RootPath"];
        var rootPath = string.IsNullOrWhiteSpace(root)
            ? Path.Combine(contentRoot, "App_Data")
            : Path.GetFullPath(root.Trim(), contentRoot);

        var images = FolderName(section, "ImagesFolder", DefaultImagesFolder);
        var documents = FolderName(section, "DocumentsFolder", DefaultDocumentsFolder);
        if (string.Equals(images, documents, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"{SectionName}:ImagesFolder and {SectionName}:DocumentsFolder must name different folders, "
                + $"not both '{images}': images are served to everyone and documents are not.");
        }

        var publicBase = (section["PublicBasePath"] ?? DefaultPublicBasePath).Trim().TrimEnd('/');
        if (publicBase.Length < 2 || publicBase[0] != '/')
        {
            throw new InvalidOperationException(
                $"{SectionName}:PublicBasePath must be a path that starts with '/', such as '{DefaultPublicBasePath}'.");
        }

        return new FileStorageOptions(rootPath, images, documents, publicBase);
    }

    private static string FolderName(IConfigurationSection section, string key, string fallback)
    {
        var value = section[key];
        var name = string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

        if (name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new InvalidOperationException(
                $"{SectionName}:{key} must be one folder name such as '{fallback}', not '{name}': "
                + $"the folder is created under {SectionName}:RootPath.");
        }

        return name;
    }
}
