using LumaBeauty.Application.Administration;
using LumaBeauty.Domain.Catalog;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.Repositories;

/// <summary>SQL Server error numbers: unique index or primary key violated, and foreign key violated.</summary>
internal static class ReferenceDataSqlErrors
{
    public static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.GetBaseException() is SqlException { Number: 2601 or 2627 };

    public static bool IsForeignKeyViolation(Exception exception) =>
        exception.GetBaseException() is SqlException { Number: 547 };
}

public sealed class BrandAdminRepository : IBrandRepository
{
    private readonly ApplicationDbContext _db;

    public BrandAdminRepository(ApplicationDbContext db) => _db = db;

    public Task<Brand?> GetForUpdateAsync(string id, CancellationToken cancellationToken = default) =>
        _db.Brands.FirstOrDefaultAsync(brand => brand.Id == id, cancellationToken);

    public Task<bool> NameInUseAsync(string name, string? exceptId, CancellationToken cancellationToken = default)
    {
        var lowered = name.ToLowerInvariant();
        return _db.Brands.AnyAsync(
            brand => brand.Name.ToLower() == lowered && (exceptId == null || brand.Id != exceptId),
            cancellationToken);
    }

    public Task<bool> SlugInUseAsync(string slug, CancellationToken cancellationToken = default) =>
        _db.Brands.AnyAsync(brand => brand.Slug == slug, cancellationToken);

    public async Task<bool> TryAddAsync(Brand brand, CancellationToken cancellationToken = default)
    {
        _db.Brands.Add(brand);
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when (ReferenceDataSqlErrors.IsUniqueViolation(exception))
        {
            _db.Entry(brand).State = EntityState.Detached;
            return false;
        }
    }

    public async Task<bool> TrySaveAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when (ReferenceDataSqlErrors.IsUniqueViolation(exception))
        {
            return false;
        }
    }

    public async Task<ReferenceDeleteOutcome> TryDeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        try
        {
            var deleted = await _db.Brands
                .Where(brand => brand.Id == id && !brand.Products.Any())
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

        return await _db.Brands.AnyAsync(brand => brand.Id == id, cancellationToken)
            ? ReferenceDeleteOutcome.InUse
            : ReferenceDeleteOutcome.NotFound;
    }
}
