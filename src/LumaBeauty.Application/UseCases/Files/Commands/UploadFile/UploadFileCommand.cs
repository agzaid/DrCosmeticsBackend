using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.Files;
using LumaBeauty.Application.Localization;
using LumaBeauty.Application.UseCases.Files.Common;
using LumaBeauty.Domain.Files;
using Microsoft.Extensions.Localization;

namespace LumaBeauty.Application.UseCases.Files.Commands.UploadFile;

/// <summary>Stores one uploaded file: its bytes in the folder for its kind, a record of it in the document schema.</summary>
/// <param name="Content">The file's bytes; <see langword="null"/> when the request carried no file at all.</param>
/// <param name="FileName">What the client called it. Only ever shown or used to name a download.</param>
/// <param name="ContentType">What the client declared it to be. A claim, checked against the bytes.</param>
/// <param name="Length">The size the client declared, in bytes. The bytes themselves are counted again.</param>
public sealed record UploadFileCommand(
    FileKind Kind,
    Stream? Content,
    string? FileName,
    string? ContentType,
    long Length) : IRequest<Result<StoredFileDto>>;

public sealed class UploadFileCommandHandler : IRequestHandler<UploadFileCommand, Result<StoredFileDto>>
{
    private readonly IFileStorage _storage;
    private readonly IStoredFileRepository _files;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly IStringLocalizer<ApplicationMessages> _text;

    public UploadFileCommandHandler(
        IFileStorage storage,
        IStoredFileRepository files,
        IUnitOfWork unitOfWork,
        ICurrentUser currentUser,
        IClock clock,
        IStringLocalizer<ApplicationMessages> text)
    {
        _storage = storage;
        _files = files;
        _unitOfWork = unitOfWork;
        _currentUser = currentUser;
        _clock = clock;
        _text = text;
    }

    public async Task<Result<StoredFileDto>> Handle(
        UploadFileCommand command,
        CancellationToken cancellationToken)
    {
        var kind = command.Kind;
        var policy = FilePolicy.For(kind);

        // The validator judged what the client said about the file. These checks judge the bytes themselves, which
        // is the only thing that can be trusted.
        var content = await BoundedRead.ReadAtMostAsync(
            command.Content ?? Stream.Null, policy.MaxBytes, cancellationToken);
        if (content is not { } bytes)
        {
            return Refuse(FileMessages.TooLarge(kind), policy.MaxMegabytes);
        }

        if (bytes.IsEmpty)
        {
            return Refuse(FileMessages.Choose(kind));
        }

        var type = policy.Identify(bytes, command.ContentType);
        if (type is null)
        {
            return Refuse(FileMessages.Unsupported(kind));
        }

        // Named by the server, never by the client: the id is the name, so two uploads never meet and a path can
        // never be smuggled in through a file name.
        var id = Guid.NewGuid();
        var storedName = $"{id:N}{type.Extension}";
        await _storage.SaveAsync(kind, storedName, bytes, cancellationToken);

        var file = new StoredFile
        {
            Id = id,
            Kind = kind,
            OriginalName = FileNames.Clean(command.FileName),
            StoredName = storedName,
            ContentType = type.ContentType,
            SizeBytes = bytes.Length,
            UploadedBy = _currentUser.Id,
            UploadedAtUtc = _clock.UtcNow
        };

        _files.Add(file);
        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            // The record is what makes the file known. Without it the file is litter nobody can find, so it goes.
            _storage.Delete(kind, storedName);
            throw;
        }

        return Result<StoredFileDto>.Ok(new StoredFileDto(
            id,
            kind,
            file.OriginalName,
            file.ContentType,
            file.SizeBytes,
            _storage.PublicUrl(kind, storedName),
            file.UploadedAtUtc));
    }

    /// <summary>
    /// A refusal looks exactly like one from the validator: the problem is on the <c>file</c> field and, being the
    /// only one, is also the summary.
    /// </summary>
    private Result<StoredFileDto> Refuse(string key, params object[] arguments)
    {
        var message = _text[key, arguments].Value;
        return Result<StoredFileDto>.Fail(AppError.Validation(
            new Dictionary<string, string[]> { ["file"] = [message] },
            message));
    }
}
