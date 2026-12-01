using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.ReadQueries;

public sealed class BrandAdminReadQueries : IBrandAdminReadQueries
{
    private readonly ApplicationDbContext _db;

    public BrandAdminReadQueries(ApplicationDbContext db) => _db = db;

    public async Task<IReadOnlyList<BrandAdminDto>> GetBrandsAsync(CancellationToken cancellationToken = default)
    {
        var rows = await Rows(_db.Brands.AsNoTracking()).ToListAsync(cancellationToken);
        return rows
            .OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
            .Select(ToDto)
            .ToList();
    }

    public async Task<BrandAdminDto?> FindBrandAsync(string id, CancellationToken cancellationToken = default)
    {
        var row = await Rows(_db.Brands.AsNoTracking().Where(brand => brand.Id == id))
            .FirstOrDefaultAsync(cancellationToken);
        return row is null ? null : ToDto(row);
    }

    private static IQueryable<BrandRow> Rows(IQueryable<Domain.Catalog.Brand> brands) =>
        brands.Select(brand => new BrandRow
        {
            Id = brand.Id,
            Slug = brand.Slug,
            Name = brand.Name,
            Origin = brand.Origin,
            LogoUrl = brand.LogoUrl,
            ProductCount = brand.Products.Count()
        });

    private static BrandAdminDto ToDto(BrandRow row) =>
        new(row.Id, row.Slug, row.Name, row.Origin, row.LogoUrl, row.ProductCount);

    private sealed class BrandRow
    {
        public string Id { get; set; } = string.Empty;
        public string Slug { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Origin { get; set; } = string.Empty;
        public string? LogoUrl { get; set; }
        public int ProductCount { get; set; }
    }
}

public sealed class CategoryAdminReadQueries : ICategoryAdminReadQueries
{
    private readonly ApplicationDbContext _db;

    public CategoryAdminReadQueries(ApplicationDbContext db) => _db = db;

    public async Task<IReadOnlyList<CategoryAdminDto>> GetCategoriesAsync(CancellationToken cancellationToken = default)
    {
        var rows = await Rows(_db.Categories.AsNoTracking()).ToListAsync(cancellationToken);
        return rows
            .OrderBy(row => row.SortOrder)
            .ThenBy(row => row.Slug, StringComparer.Ordinal)
            .Select(ToDto)
            .ToList();
    }

    public async Task<CategoryAdminDto?> FindCategoryAsync(string id, CancellationToken cancellationToken = default)
    {
        var row = await Rows(_db.Categories.AsNoTracking().Where(category => category.Id == id))
            .FirstOrDefaultAsync(cancellationToken);
        return row is null ? null : ToDto(row);
    }

    private static IQueryable<CategoryRow> Rows(IQueryable<Domain.Catalog.Category> categories) =>
        categories.Select(category => new CategoryRow
        {
            Id = category.Id,
            Slug = category.Slug,
            NameEn = category.Name.En,
            NameAr = category.Name.Ar,
            DescriptionEn = category.Description.En,
            DescriptionAr = category.Description.Ar,
            IconName = category.IconName,
            ImageUrl = category.ImageUrl,
            SortOrder = category.SortOrder,
            ProductCount = category.Products.Count(),
            Active = category.Active
        });

    private static CategoryAdminDto ToDto(CategoryRow row) => new(
        row.Id,
        row.Slug,
        new LocalizedDto(row.NameEn, row.NameAr),
        new LocalizedDto(row.DescriptionEn, row.DescriptionAr),
        row.IconName,
        row.ImageUrl,
        row.ProductCount,
        row.Active);

    private sealed class CategoryRow
    {
        public string Id { get; set; } = string.Empty;
        public string Slug { get; set; } = string.Empty;
        public string NameEn { get; set; } = string.Empty;
        public string NameAr { get; set; } = string.Empty;
        public string DescriptionEn { get; set; } = string.Empty;
        public string DescriptionAr { get; set; } = string.Empty;
        public string IconName { get; set; } = string.Empty;
        public string ImageUrl { get; set; } = string.Empty;
        public int SortOrder { get; set; }
        public int ProductCount { get; set; }
        public bool Active { get; set; }
    }
}
