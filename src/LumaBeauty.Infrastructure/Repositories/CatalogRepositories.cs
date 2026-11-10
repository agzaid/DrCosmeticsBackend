using System.Data;
using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Catalog;
using LumaBeauty.Domain.Common;
using LumaBeauty.Domain.Promotions;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace LumaBeauty.Infrastructure.Repositories;

public sealed class ProductRepository : IProductRepository
{
    private readonly ApplicationDbContext _db;

    public ProductRepository(ApplicationDbContext db) => _db = db;

    public Task<Product?> GetByIdAsync(string productId, CancellationToken cancellationToken = default) =>
        _db.Products
            .Include(product => product.Variants)
            .Include(product => product.Images)
            .FirstOrDefaultAsync(product => product.Id == productId, cancellationToken);

    public async Task<IReadOnlyList<CheckoutVariantInfo>> GetCheckoutVariantsAsync(
        IReadOnlyCollection<string> variantIds, CancellationToken cancellationToken = default)
    {
        var ids = variantIds.ToList();

        var rows = await _db.ProductVariants
            .AsNoTracking()
            .Where(variant => ids.Contains(variant.Id))
            .Select(variant => new
            {
                variant.ProductId,
                VariantId = variant.Id,
                variant.Sku,
                ProductNameEn = variant.Product!.Name.En,
                ProductNameAr = variant.Product!.Name.Ar,
                BrandName = variant.Product!.Brand!.Name,
                ShadeEn = variant.ShadeName != null ? variant.ShadeName.En : null,
                ShadeAr = variant.ShadeName != null ? variant.ShadeName.Ar : null,
                variant.ShadeHex,
                variant.Size,
                variant.Price,
                variant.Stock,
                variant.IsActive,
                Published = variant.Product!.Status == ProductStatus.Published,
                Image = variant.Product!.Images
                    .OrderBy(image => image.SortOrder)
                    .Select(image => image.Url)
                    .FirstOrDefault()
            })
            .ToListAsync(cancellationToken);

        return rows.Select(row => new CheckoutVariantInfo(
                row.ProductId,
                row.VariantId,
                row.Sku,
                LocalizedText.Create(row.ProductNameEn, row.ProductNameAr),
                row.BrandName,
                row.ShadeEn is null && row.ShadeAr is null ? null : LocalizedText.Create(row.ShadeEn, row.ShadeAr),
                row.ShadeHex,
                row.Size,
                row.Price,
                row.Stock,
                row.IsActive,
                row.Published,
                row.Image ?? string.Empty))
            .ToList();
    }

    public Task<bool> SkuExistsAsync(
        string sku, string? exceptVariantId, CancellationToken cancellationToken = default) =>
        _db.ProductVariants.AnyAsync(
            variant => variant.Sku == sku && (exceptVariantId == null || variant.Id != exceptVariantId),
            cancellationToken);

    public async Task<Brand?> FindBrandAsync(string brandIdOrName, CancellationToken cancellationToken = default)
    {
        var value = (brandIdOrName ?? string.Empty).Trim();
        return await _db.Brands
            .AsNoTracking()
            .FirstOrDefaultAsync(
                brand => brand.Id == value || brand.Name == value, cancellationToken);
    }

    public Task<Category?> FindCategoryAsync(string categoryId, CancellationToken cancellationToken = default) =>
        _db.Categories.AsNoTracking()
            .FirstOrDefaultAsync(category => category.Id == categoryId, cancellationToken);

    public async Task AddAsync(Product product, CancellationToken cancellationToken = default) =>
        await _db.Products.AddAsync(product, cancellationToken);

    public async Task<StockMovement?> TryDeductStockAsync(
        string variantId, int quantity, DateTime nowUtc, CancellationToken cancellationToken = default)
    {
        var movement = await ExecuteStockUpdateAsync(
            """
            UPDATE ProductVariants
            SET Stock = Stock - @quantity, UpdatedAtUtc = @now
            OUTPUT deleted.Stock, inserted.Stock
            WHERE Id = @id AND IsActive = 1 AND Stock >= @quantity
            """,
            command =>
            {
                AddParameter(command, "@quantity", quantity);
                AddParameter(command, "@id", variantId);
                AddParameter(command, "@now", nowUtc);
            },
            cancellationToken);

        return movement;
    }

    public async Task<StockAdjustOutcome> TryAdjustStockAsync(
        string productId,
        string variantId,
        int? delta,
        int? newStock,
        byte[]? expectedVersion,
        DateTime nowUtc,
        CancellationToken cancellationToken = default)
    {
        var movement = delta is not null
            ? await ExecuteStockUpdateAsync(
                """
                UPDATE ProductVariants
                SET Stock = Stock + @delta, UpdatedAtUtc = @now
                OUTPUT deleted.Stock, inserted.Stock
                WHERE Id = @id AND ProductId = @productId AND Stock + @delta >= 0
                """,
                command =>
                {
                    AddParameter(command, "@delta", delta.Value);
                    AddParameter(command, "@id", variantId);
                    AddParameter(command, "@productId", productId);
                    AddParameter(command, "@now", nowUtc);
                },
                cancellationToken)
            : await ExecuteStockUpdateAsync(
                """
                UPDATE ProductVariants
                SET Stock = @newStock, UpdatedAtUtc = @now
                OUTPUT deleted.Stock, inserted.Stock
                WHERE Id = @id AND ProductId = @productId AND RowVersion = @version
                """,
                command =>
                {
                    AddParameter(command, "@newStock", newStock!.Value);
                    AddParameter(command, "@version", expectedVersion!, DbType.Binary);
                    AddParameter(command, "@id", variantId);
                    AddParameter(command, "@productId", productId);
                    AddParameter(command, "@now", nowUtc);
                },
                cancellationToken);

        if (movement is { } applied)
        {
            return new StockAdjustOutcome(
                StockAdjustStatus.Applied,
                new InventoryAdjustResult(productId, variantId, applied.PreviousStock, applied.NewStock));
        }

        var exists = await _db.ProductVariants
            .AsNoTracking()
            .AnyAsync(variant => variant.Id == variantId && variant.ProductId == productId, cancellationToken);

        return new StockAdjustOutcome(exists ? StockAdjustStatus.Conflict : StockAdjustStatus.NotFound);
    }

    /// <summary>
    /// Runs one guarded UPDATE ... OUTPUT on the context's connection and transaction. The previous and new
    /// stock come from the statement itself, so they stay exact when other writers interleave.
    /// </summary>
    private async Task<StockMovement?> ExecuteStockUpdateAsync(
        string sql, Action<System.Data.Common.DbCommand> bind, CancellationToken cancellationToken)
    {
        var connection = _db.Database.GetDbConnection();
        var opened = connection.State != ConnectionState.Open;
        if (opened)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            await using var command = connection.CreateCommand();
            command.Transaction = _db.Database.CurrentTransaction?.GetDbTransaction();
            command.CommandText = sql;
            bind(command);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            return await reader.ReadAsync(cancellationToken)
                ? new StockMovement(reader.GetInt32(0), reader.GetInt32(1))
                : null;
        }
        finally
        {
            if (opened)
            {
                await connection.CloseAsync();
            }
        }
    }

    private static void AddParameter(
        System.Data.Common.DbCommand command, string name, object value, DbType? type = null)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        if (type is not null)
        {
            parameter.DbType = type.Value;
        }

        command.Parameters.Add(parameter);
    }
}

public sealed class BannerRepository : IBannerRepository
{
    private readonly ApplicationDbContext _db;

    public BannerRepository(ApplicationDbContext db) => _db = db;

    public async Task<IReadOnlyList<PromotionalBanner>> GetAllAsync(CancellationToken cancellationToken = default) =>
        await _db.PromotionalBanners.ToListAsync(cancellationToken);

    public Task<bool> ExistsAsync(string bannerId, CancellationToken cancellationToken = default) =>
        _db.PromotionalBanners.AnyAsync(banner => banner.Id == bannerId, cancellationToken);

    public async Task AddAsync(PromotionalBanner banner, CancellationToken cancellationToken = default) =>
        await _db.PromotionalBanners.AddAsync(banner, cancellationToken);

    public Task<PromotionalBanner?> GetForUpdateAsync(string bannerId, CancellationToken cancellationToken = default) =>
        _db.PromotionalBanners.FirstOrDefaultAsync(banner => banner.Id == bannerId, cancellationToken);

    public void Remove(PromotionalBanner banner) => _db.PromotionalBanners.Remove(banner);
}
