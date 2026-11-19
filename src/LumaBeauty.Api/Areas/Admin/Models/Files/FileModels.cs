using LumaBeauty.Application.Files;
using LumaBeauty.Domain.Files;

namespace LumaBeauty.Api.Areas.Admin.Models.Files;

/// <summary>The file library page: what was found, and the filter that found it.</summary>
/// <param name="Kind">The kind being shown, or <see langword="null"/> for both.</param>
public sealed record FileIndexModel(
    PagedStoredFilesDto Files,
    FileKind? Kind,
    string? Search)
{
    /// <summary>The value the kind filter's select shows: the query-string word, empty for both.</summary>
    public string KindFilter => Kind switch
    {
        FileKind.Image => "image",
        FileKind.Document => "document",
        _ => string.Empty
    };

    /// <summary>A size in whole units, so a list of files lines up: 964 KB, 1.2 MB.</summary>
    public static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024d:0} KB",
        _ => $"{bytes / (1024d * 1024d):0.0} MB"
    };
}
