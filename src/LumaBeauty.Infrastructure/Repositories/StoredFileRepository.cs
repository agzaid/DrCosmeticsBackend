using LumaBeauty.Application.Files;
using LumaBeauty.Domain.Files;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.Repositories;

public sealed class StoredFileRepository : IStoredFileRepository
{
    private readonly ApplicationDbContext _db;

    public StoredFileRepository(ApplicationDbContext db) => _db = db;

    public void Add(StoredFile file) => _db.StoredFiles.Add(file);

    public Task<StoredFile?> FindAsync(Guid id, CancellationToken cancellationToken = default) =>
        _db.StoredFiles.AsNoTracking().FirstOrDefaultAsync(file => file.Id == id, cancellationToken);
}
