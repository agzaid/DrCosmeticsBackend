using LumaBeauty.Api.Common;
using LumaBeauty.Api.Hosting;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.Files;
using LumaBeauty.Application.UseCases.Files.Commands.UploadFile;
using LumaBeauty.Application.UseCases.Files.Queries.DownloadFile;
using LumaBeauty.Application.UseCases.Files.Queries.GetStoredFilesPaginated;
using LumaBeauty.Domain.Files;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.Api.Controllers;

/// <summary>
/// Where the front end sends the files it uploads: product, category, brand and banner images, and documents. It only
/// receives the upload and hands it to the use case; where the bytes are kept (the <c>FileStorage</c> settings), what
/// is recorded about them (the <c>document</c> schema), which files are accepted, and the language of every refusal
/// are the use case's and the host's business, so the same rules hold for the administration pages that upload with
/// their forms.
/// </summary>
[Route("api/v1/files")]
[Tags("Files")]
[Authorize(Policy = AdminArea.Policy)]
public sealed class FilesController : ApiControllerBase
{
    private readonly IMediator _mediator;

    public FilesController(IMediator mediator) => _mediator = mediator;

    /// <summary>
    /// One page of what has been uploaded, newest first: <c>?kind=image|document</c> narrows it to one kind and
    /// <c>?search=</c> to a word in the name. It is how an image is found again to be reused, and the only way to
    /// reach a document, which has no public address.
    /// </summary>
    [HttpGet(Name = "ListFiles")]
    public async Task<IActionResult> List(
        [FromQuery] FileKind? kind,
        [FromQuery] string? search,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 0,
        CancellationToken cancellationToken = default)
    {
        var found = await _mediator.Send(
            new GetStoredFilesPaginatedQuery(kind, search, page, pageSize), cancellationToken);

        return Ok(new
        {
            items = found.Items.Select(Describe),
            page = found.Page,
            pageSize = found.PageSize,
            total = found.Total
        });
    }

    /// <summary>
    /// Stores one image (JPEG, PNG or WebP, up to 5 MB) and answers with <c>201</c> and its public address. The file
    /// is the first file part of a multipart form; a request that is not a form, or carries no file, is refused with the
    /// reason on the <c>file</c> field.
    /// </summary>
    [HttpPost("images", Name = "UploadImage")]
    public Task<IActionResult> UploadImage(CancellationToken cancellationToken) =>
        UploadAsync(FileKind.Image, cancellationToken);

    /// <summary>
    /// Stores one document (PDF, Word .docx, Excel .xlsx, CSV or text, up to 8 MB) and answers with <c>201</c>. A
    /// document is not public: its address is this controller's <see cref="Download"/>, which needs an administrator.
    /// </summary>
    [HttpPost("documents", Name = "UploadDocument")]
    public Task<IActionResult> UploadDocument(CancellationToken cancellationToken) =>
        UploadAsync(FileKind.Document, cancellationToken);

    /// <summary>Sends a stored file (image or document) as a download under the name it was uploaded with.</summary>
    [HttpGet("{id:guid}", Name = "DownloadFile")]
    public async Task<IActionResult> Download(Guid id, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new DownloadFileQuery(id), cancellationToken);
        if (!result.IsSuccess)
        {
            return ProblemFrom(result.Error!);
        }

        // The file result disposes the stream once the response is written.
        var file = result.Value!;
        return File(file.Content, file.ContentType, file.FileName, enableRangeProcessing: true);
    }

    private async Task<IActionResult> UploadAsync(FileKind kind, CancellationToken cancellationToken)
    {
        var file = await FirstFileAsync(cancellationToken);

        // A request with no file is still sent to the use case: its validator owns the message, in the language of the
        // request, so no refusal is worded here.
        await using var content = file?.OpenReadStream();
        var result = await _mediator.Send(
            new UploadFileCommand(kind, content, file?.FileName, file?.ContentType, file?.Length ?? 0),
            cancellationToken);
        if (!result.IsSuccess)
        {
            return ProblemFrom(result.Error!);
        }

        return StatusCode(StatusCodes.Status201Created, Describe(result.Value!));
    }

    /// <summary>
    /// How a stored file is described on the wire, the same for an upload's answer and for a row of the library. A
    /// document has no public address, so its <c>url</c> is this controller's download, which needs an administrator.
    /// </summary>
    private object Describe(StoredFileDto stored) => new
    {
        id = stored.Id,
        kind = stored.Kind.ToString().ToLowerInvariant(),
        fileName = stored.FileName,
        contentType = stored.ContentType,
        sizeBytes = stored.SizeBytes,
        url = stored.PublicUrl ?? Url.RouteUrl("DownloadFile", new { id = stored.Id }),
        uploadedAtUtc = stored.UploadedAtUtc
    };

    /// <summary>
    /// The first file of the request's multipart form. A request that is not a form has no file as far as the use case
    /// is concerned, and so has one whose form has no file part. (A form that cannot be parsed at all never gets here:
    /// MVC reads the form first, and answers a 400 on its own.)
    /// </summary>
    private async Task<IFormFile?> FirstFileAsync(CancellationToken cancellationToken)
    {
        if (!Request.HasFormContentType)
        {
            return null;
        }

        var form = await Request.ReadFormAsync(cancellationToken);
        return form.Files.FirstOrDefault();
    }
}
