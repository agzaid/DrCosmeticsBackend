using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.Files;
using LumaBeauty.Domain.Files;

namespace LumaBeauty.Application.UseCases.Files.Queries.GetStoredFilesPaginated;

/// <summary>
/// One page of the file library: what has been uploaded, newest first. It is how an administrator finds an image to
/// reuse and how a document — which has no public address — is reached at all.
/// </summary>
/// <param name="Kind">Images only, documents only, or <see langword="null"/> for both.</param>
/// <param name="Search">A word in the name the file was uploaded under; empty for everything.</param>
public sealed record GetStoredFilesPaginatedQuery(
    FileKind? Kind,
    string? Search,
    int Page,
    int PageSize) : IRequest<PagedStoredFilesDto>;

public sealed class GetStoredFilesPaginatedQueryHandler
    : IRequestHandler<GetStoredFilesPaginatedQuery, PagedStoredFilesDto>
{
    public const int DefaultPageSize = 24;
    public const int MaxPageSize = 100;

    private readonly IStoredFileReadQueries _reads;
    private readonly IFileStorage _storage;

    public GetStoredFilesPaginatedQueryHandler(IStoredFileReadQueries reads, IFileStorage storage)
    {
        _reads = reads;
        _storage = storage;
    }

    /// <summary>
    /// Where a file can be loaded from is the storage's business, not the database's — the rows hold no path — so the
    /// public address is added here, for the same reason the upload answer carries one.
    /// </summary>
    public async Task<PagedStoredFilesDto> Handle(
        GetStoredFilesPaginatedQuery query,
        CancellationToken cancellationToken)
    {
        var page = Paging.ClampPage(query.Page);
        var pageSize = query.PageSize <= 0 ? DefaultPageSize : Math.Min(query.PageSize, MaxPageSize);
        var search = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim();

        var found = await _reads.SearchAsync(
            new StoredFileSearchRequest(query.Kind, search, page, pageSize), cancellationToken);

        var items = found.Rows
            .Select(row => new StoredFileDto(
                row.Id,
                row.Kind,
                row.OriginalName,
                row.ContentType,
                row.SizeBytes,
                _storage.PublicUrl(row.Kind, row.StoredName),
                row.UploadedAtUtc))
            .ToList();

        return new PagedStoredFilesDto(items, page, pageSize, found.Total);
    }
}
