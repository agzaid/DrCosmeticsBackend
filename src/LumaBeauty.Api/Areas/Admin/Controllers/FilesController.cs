using LumaBeauty.Api.Areas.Admin.Infrastructure;
using LumaBeauty.Api.Areas.Admin.Models.Files;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Files.Queries.GetStoredFilesPaginated;
using LumaBeauty.Domain.Files;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.Api.Areas.Admin.Controllers;

/// <summary>
/// Everything that has been uploaded, in one place: the pictures the catalog pages put on products, brands,
/// categories and banners, and the documents, which have no public address and can be reached no other way. Uploading
/// here goes through the same files API every form uses, so a file is stored, named and recorded the same way
/// wherever it came from.
/// </summary>
[AdminNav("Files", "folder2-open", 140, Group = "Catalog")]
public sealed class FilesController : AdminControllerBase
{
    private const int PageSize = 24;

    private readonly IMediator _mediator;

    public FilesController(IMediator mediator) => _mediator = mediator;

    /// <param name="kind"><c>image</c> or <c>document</c>; anything else shows both.</param>
    [HttpGet]
    public async Task<IActionResult> Index(
        string? kind, string? search, int page = 1, CancellationToken cancellationToken = default)
    {
        var filter = kind switch
        {
            "image" => FileKind.Image,
            "document" => FileKind.Document,
            _ => (FileKind?)null
        };

        var found = await _mediator.Send(
            new GetStoredFilesPaginatedQuery(filter, search, page, PageSize), cancellationToken);

        return View(new FileIndexModel(found, filter, search));
    }
}
