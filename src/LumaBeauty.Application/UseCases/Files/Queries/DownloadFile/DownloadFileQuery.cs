using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.Files;
using LumaBeauty.Application.Localization;
using Microsoft.Extensions.Localization;

namespace LumaBeauty.Application.UseCases.Files.Queries.DownloadFile;

/// <summary>Opens a stored file for sending. The caller owns the stream in the answer and disposes it.</summary>
public sealed record DownloadFileQuery(Guid Id) : IRequest<Result<FileDownloadDto>>;

public sealed class DownloadFileQueryHandler : IRequestHandler<DownloadFileQuery, Result<FileDownloadDto>>
{
    private readonly IStoredFileRepository _files;
    private readonly IFileStorage _storage;
    private readonly IStringLocalizer<ApplicationMessages> _text;

    public DownloadFileQueryHandler(
        IStoredFileRepository files,
        IFileStorage storage,
        IStringLocalizer<ApplicationMessages> text)
    {
        _files = files;
        _storage = storage;
        _text = text;
    }

    public async Task<Result<FileDownloadDto>> Handle(
        DownloadFileQuery query,
        CancellationToken cancellationToken)
    {
        var id = query.Id;
        var file = await _files.FindAsync(id, cancellationToken);

        // A record whose file is not on disk is as missing as no record: the caller can do nothing about either.
        var content = file is null ? null : _storage.OpenRead(file.Kind, file.StoredName);
        if (file is null || content is null)
        {
            return Result<FileDownloadDto>.Fail(AppError.Of(ErrorCodes.NotFound, _text[FileMessages.NotFound].Value));
        }

        return Result<FileDownloadDto>.Ok(new FileDownloadDto(content, file.OriginalName, file.ContentType, content.Length));
    }
}
