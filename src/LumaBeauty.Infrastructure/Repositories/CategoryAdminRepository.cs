using LumaBeauty.Application.Administration;
using LumaBeauty.Domain.Catalog;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.Repositories;

public sealed class CategoryAdminRepository : ICategoryRepository
{
    private readonly ApplicationDbContext _db;

    public CategoryAdminRepository(ApplicationDbContext db) => _db = db;

    public Task<Category?> GetForUpdateAsync(string id, CancellationToken cancellationToken = default) =>
        _db.Categories.FirstOrDefaultAsync(category => category.Id == id, cancellationToken);

    public Task<bool> SlugInUseAsync(string slug, CancellationToken cancellationToken = default) =>
        _db.Categories.AnyAsync(category => category.Slug == slug, cancellationToken);

    public async Task<int> NextSortOrderAsync(CancellationToken cancellationToken = default) =>
        (await _db.Categories.MaxAsync(category => (int?)category.SortOrder, cancellationToken) ?? -1) + 1;

    public async Task<bool> TryAddAsync(Category category, CancellationToken cancellationToken = default)
    {
        _db.Categories.Add(category);
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when (ReferenceDataSqlErrors.IsUniqueViolation(exception))
        {
            _db.Entry(category).State = EntityState.Detached;
            return false;
        }
    }

    public async Task<ReferenceDeleteOutcome> TryDeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        try
        {
            var deleted = await _db.Categories
                .Where(category => category.Id == id && !category.Products.Any())
                .ExecuteDeleteAsync(cancellationToken);
            if (deleted > 0)
            {
                return ReferenceDeleteOutcome.Deleted;
            }
        }
        catch (Exception exception) when (ReferenceDataSqlErrors.IsForeignKeyViolation(exception))
        {
            // A product was added between the check and the delete; the foreign key refused the delete.
            return ReferenceDeleteOutcome.InUse;
        }

        return await _db.Categories.AnyAsync(category => category.Id == id, cancellationToken)
            ? ReferenceDeleteOutcome.InUse
            : ReferenceDeleteOutcome.NotFound;
    }
}
