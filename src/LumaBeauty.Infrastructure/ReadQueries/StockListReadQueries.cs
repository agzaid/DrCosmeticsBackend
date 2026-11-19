using LumaBeauty.Application.Administration;
using LumaBeauty.Application.UseCases.Stock.Queries.GetStockList;
using LumaBeauty.Domain.Catalog;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.ReadQueries;

/// <summary>Variants with their product and row version, for the stock administration pages.</summary>
public sealed class StockListReadQueries : IStockListReadQueries
{
    private readonly ApplicationDbContext _db;

    public StockListReadQueries(ApplicationDbContext db) => _db = db;

    public async Task<PagedStockDto> SearchAsync(
        GetStockListQuery query, CancellationToken cancellationToken = default)
    {
        // Retired (archived) products are not stocked any more; their variants stay reachable by address.
        var variants = _db.ProductVariants
            .AsNoTracking()
            .Where(variant => variant.Product!.Status != ProductStatus.Archived);

        if (query.ActiveOnly)
        {
            variants = variants.Where(variant => variant.IsActive);
        }

        variants = query.State switch
        {
            "out" => variants.Where(variant => variant.Stock == 0),
            "low" => variants.Where(variant => variant.Stock > 0 && variant.Stock <= StockLevels.LowMax),
            "in" => variants.Where(variant => variant.Stock > StockLevels.LowMax),
            _ => variants
        };

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            var sku = term.ToUpperInvariant();

            variants = variants.Where(variant =>
                variant.Sku.Contains(sku)
                || variant.Product!.Name.En.Contains(term)
                || variant.Product!.Name.Ar.Contains(term)
                || (variant.ShadeName != null
                    && (variant.ShadeName.En.Contains(term) || variant.ShadeName.Ar.Contains(term))));
        }

        var total = await variants.CountAsync(cancellationToken);

        var ordered = query.Sort switch
        {
            "stock-desc" => variants.OrderByDescending(variant => variant.Stock).ThenBy(variant => variant.Sku),
            "sku" => variants.OrderBy(variant => variant.Sku),
            "product" => variants.OrderBy(variant => variant.Product!.Name.En).ThenBy(variant => variant.Sku),
            _ => variants.OrderBy(variant => variant.Stock).ThenBy(variant => variant.Sku)
        };

        var rows = await Project(ordered.Skip((query.Page - 1) * query.PageSize).Take(query.PageSize))
            .ToListAsync(cancellationToken);

        return new PagedStockDto(rows.Select(Map).ToList(), query.Page, query.PageSize, total);
    }

    public async Task<StockVariantDto?> GetVariantAsync(
        string variantId, CancellationToken cancellationToken = default)
    {
        var row = await Project(_db.ProductVariants.AsNoTracking().Where(variant => variant.Id == variantId))
            .FirstOrDefaultAsync(cancellationToken);

        return row is null ? null : Map(row);
    }

    private static IQueryable<VariantRow> Project(IQueryable<ProductVariant> query) =>
        query.Select(variant => new VariantRow
        {
            VariantId = variant.Id,
            ProductId = variant.ProductId,
            ProductNameEn = variant.Product!.Name.En,
            ProductNameAr = variant.Product!.Name.Ar,
            ImageUrl = variant.Product!.Images.OrderBy(image => image.SortOrder).Select(image => image.Url).FirstOrDefault(),
            Sku = variant.Sku,
            ShadeEn = variant.ShadeName != null ? variant.ShadeName.En : null,
            ShadeAr = variant.ShadeName != null ? variant.ShadeName.Ar : null,
            Size = variant.Size,
            Stock = variant.Stock,
            IsActive = variant.IsActive,
            RowVersion = variant.RowVersion
        });

    private static StockVariantDto Map(VariantRow row) => new(
        row.VariantId,
        row.ProductId,
        row.ProductNameEn,
        row.ProductNameAr,
        row.ImageUrl,
        row.Sku,
        row.ShadeEn,
        row.ShadeAr,
        row.Size,
        row.Stock,
        row.IsActive,
        Convert.ToBase64String(row.RowVersion));

    private sealed class VariantRow
    {
        public string VariantId { get; init; } = string.Empty;
        public string ProductId { get; init; } = string.Empty;
        public string ProductNameEn { get; init; } = string.Empty;
        public string ProductNameAr { get; init; } = string.Empty;
        public string? ImageUrl { get; init; }
        public string Sku { get; init; } = string.Empty;
        public string? ShadeEn { get; init; }
        public string? ShadeAr { get; init; }
        public string? Size { get; init; }
        public int Stock { get; init; }
        public bool IsActive { get; init; }
        public byte[] RowVersion { get; init; } = Array.Empty<byte>();
    }
}
