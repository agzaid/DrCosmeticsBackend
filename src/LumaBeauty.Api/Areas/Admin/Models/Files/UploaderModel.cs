using LumaBeauty.Application.Files;
using LumaBeauty.Domain.Files;

namespace LumaBeauty.Api.Areas.Admin.Models.Files;

/// <summary>
/// What the shared uploader (<c>Views/Shared/_Uploader.cshtml</c>) needs. The control sends the chosen file to the
/// files API as soon as it is picked and then fills a field with the address it gets back, so a form only ever posts
/// addresses and every page uploads under exactly the same rules.
/// </summary>
/// <param name="Kind">Which API route and which rules apply.</param>
/// <param name="InputId">
/// The file input's id. It has to be unique on the page, and is what the label points at.
/// </param>
public sealed record UploaderModel(FileKind Kind, string InputId)
{
    /// <summary>A CSS selector for the field that receives the stored address; null when a page script takes it instead.</summary>
    public string? TargetSelector { get; init; }

    /// <summary>A CSS selector for an <c>img</c> to show what was stored; null for none.</summary>
    public string? PreviewSelector { get; init; }

    public string Label { get; init; } = "Upload a file";

    /// <summary>Whether several files may be chosen at once. They are uploaded one after another, in the chosen order.</summary>
    public bool Multiple { get; init; }

    /// <summary>Extra wording under the control; the formats and the size limit are said anyway.</summary>
    public string? Note { get; init; }

    private FilePolicy Policy => FilePolicy.For(Kind);

    /// <summary>The route segment of the files API that takes this kind.</summary>
    public string Route => Kind == FileKind.Document ? "documents" : "images";

    /// <summary>
    /// What the file picker offers: the extensions the files are stored under and every type a browser may declare
    /// them as, taken from the policy so the picker and the server never disagree about what is acceptable.
    /// </summary>
    public string Accept => string.Join(
        ',',
        Policy.Types.Select(type => type.Extension)
            .Concat(Policy.Types.SelectMany(type => type.DeclaredAs))
            .Distinct(StringComparer.OrdinalIgnoreCase));

    /// <summary>The formats and the limit in words, with the limit taken from the policy.</summary>
    public string Hint
    {
        get
        {
            var formats = Kind == FileKind.Document
                ? "PDF, Word (.docx), Excel (.xlsx), CSV or text"
                : "JPEG, PNG or WebP";
            var sentence = $"{formats}, up to {Policy.MaxMegabytes} MB.";
            return Note is null ? sentence : $"{sentence} {Note}";
        }
    }
}
