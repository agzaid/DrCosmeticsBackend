using LumaBeauty.Application.Administration;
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
        StockListRequest request, CancellationToken cancellationToken = default)
    {
        // Retired (archived) products are not stocked any more; their variants stay reachable by address.
        var query = _db.ProductVariants
            .AsNoTracking()
            .Where(variant => variant.Product!.Status != ProductStatus.Archived);

        if (request.ActiveOnly)
        {
            query = query.Where(variant => variant.IsActive);
        }

        query = request.State switch
        {
            "out" => query.Where(variant => variant.Stock == 0),
            "low" => query.Where(variant => variant.Stock > 0 && variant.Stock <= StockLevels.LowMax),
            "in" => query.Where(variant => variant.Stock > StockLevels.LowMax),
            _ => query
        };

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var term = request.Search.Trim();
            var sku = term.ToUpperInvariant();

            query = query.Where(variant =>
                variant.Sku.Contains(sku)
                || variant.Product!.Name.En.Contains(term)
                || variant.Product!.Name.Ar.Contains(term)
                || (variant.ShadeName != null
                    && (variant.ShadeName.En.Contains(term) || variant.ShadeName.Ar.Contains(term))));
        }

        var total = await query.CountAsync(cancellationToken);

        var ordered = request.Sort switch
        {
            "stock-desc" => query.OrderByDescending(variant => variant.Stock).ThenBy(variant => variant.Sku),
            "sku" => query.OrderBy(variant => variant.Sku),
            "product" => query.OrderBy(variant => variant.Product!.Name.En).ThenBy(variant => variant.Sku),
            _ => query.OrderBy(variant => variant.Stock).ThenBy(variant => variant.Sku)
        };

        var rows = await Project(ordered.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize))
            .ToListAsync(cancellationToken);

        return new PagedStockDto(rows.Select(Map).ToList(), request.Page, request.PageSize, total);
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
