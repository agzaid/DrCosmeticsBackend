using LumaBeauty.Application.Files;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.ReadQueries;

/// <summary>The file library's listing, read straight from the <c>document</c> schema.</summary>
public sealed class StoredFileReadQueries : IStoredFileReadQueries
{
    private readonly ApplicationDbContext _db;

    public StoredFileReadQueries(ApplicationDbContext db) => _db = db;

    public async Task<StoredFilePage> SearchAsync(
        StoredFileSearchRequest request, CancellationToken cancellationToken = default)
    {
        var query = _db.StoredFiles.AsNoTracking();
        if (request.Kind is { } kind)
        {
            query = query.Where(file => file.Kind == kind);
        }

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var needle = SearchText.Containing(request.Search.Trim());
            query = query.Where(file => EF.Functions.Like(file.OriginalName, needle));
        }

        var total = await query.CountAsync(cancellationToken);

        // Newest first, with the id breaking ties so two uploads in the same tick keep a stable order across pages.
        var rows = await query
            .OrderByDescending(file => file.UploadedAtUtc)
            .ThenByDescending(file => file.Id)
            .Skip((request.Page - 1) * request.PageSize)
            .Take(request.PageSize)
            .Select(file => new StoredFileRow(
                file.Id,
                file.Kind,
                file.OriginalName,
                file.StoredName,
                file.ContentType,
                file.SizeBytes,
                file.UploadedAtUtc))
            .ToListAsync(cancellationToken);

        return new StoredFilePage(rows, total);
    }
}
