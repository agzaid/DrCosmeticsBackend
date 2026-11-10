using LumaBeauty.Application.Administration;
using LumaBeauty.Domain.Catalog;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.ReadQueries;

/// <summary>Variants an administrator can put into an order being entered.</summary>
public sealed class OrderEntryReadQueries : IOrderEntryReadQueries
{
    private readonly ApplicationDbContext _db;

    public OrderEntryReadQueries(ApplicationDbContext db) => _db = db;

    public async Task<IReadOnlyList<OrderEntryVariantDto>> SearchVariantsAsync(
        string term, int limit, CancellationToken cancellationToken = default)
    {
        var sku = term.ToUpperInvariant();

        var rows = await _db.ProductVariants
            .AsNoTracking()
            .Where(variant => variant.IsActive && variant.Product!.Status == ProductStatus.Published)
            .Where(variant =>
                variant.Sku.Contains(sku)
                || variant.Product!.Name.En.Contains(term)
                || variant.Product!.Name.Ar.Contains(term)
                || variant.Product!.Brand!.Name.Contains(term)
                || (variant.ShadeName != null
                    && (variant.ShadeName.En.Contains(term) || variant.ShadeName.Ar.Contains(term))))
            .OrderBy(variant => variant.Product!.Name.En)
            .ThenBy(variant => variant.Sku)
            .Take(limit)
            .Select(variant => new
            {
                variant.Id,
                variant.ProductId,
                NameEn = variant.Product!.Name.En,
                NameAr = variant.Product!.Name.Ar,
                Brand = variant.Product!.Brand!.Name,
                variant.Sku,
                ShadeEn = variant.ShadeName != null ? variant.ShadeName.En : null,
                ShadeAr = variant.ShadeName != null ? variant.ShadeName.Ar : null,
                variant.Size,
                variant.Price,
                variant.Stock,
                Image = variant.Product!.Images
                    .OrderBy(image => image.SortOrder)
                    .Select(image => image.Url)
                    .FirstOrDefault()
            })
            .ToListAsync(cancellationToken);

        return rows
            .Select(row => new OrderEntryVariantDto(
                row.Id,
                row.ProductId,
                string.IsNullOrWhiteSpace(row.NameEn) ? row.NameAr : row.NameEn,
                row.Brand,
                row.Sku,
                string.IsNullOrWhiteSpace(row.ShadeEn) ? (string.IsNullOrWhiteSpace(row.ShadeAr) ? null : row.ShadeAr) : row.ShadeEn,
                row.Size,
                row.Price,
                row.Stock,
                row.Image))
            .ToList();
    }
}
