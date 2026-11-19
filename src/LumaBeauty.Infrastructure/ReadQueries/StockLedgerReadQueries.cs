using LumaBeauty.Application.Administration;
using LumaBeauty.Application.UseCases.Stock.Queries.GetStockLedger;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.ReadQueries;

/// <summary>
/// The stock ledger (InventoryAdjustments) with the product, the order number and the person resolved by joining
/// the catalogue, the orders and the users, so a page shows words instead of ids. Rows whose variant, order or user
/// is gone (or never existed, like the "guest" actor of a visitor's checkout) keep the raw ids.
/// </summary>
public sealed class StockLedgerReadQueries : IStockLedgerReadQueries
{
    private readonly ApplicationDbContext _db;

    public StockLedgerReadQueries(ApplicationDbContext db) => _db = db;

    public async Task<PagedStockLedgerDto> SearchAsync(
        GetStockLedgerQuery query, CancellationToken cancellationToken = default)
    {
        var entries = _db.InventoryAdjustments.AsNoTracking().AsQueryable();

        if (query.VariantId is not null)
        {
            entries = entries.Where(entry => entry.VariantId == query.VariantId);
        }

        if (query.FromUtc is { } from)
        {
            entries = entries.Where(entry => entry.OccurredAtUtc >= from);
        }

        if (query.ToUtc is { } to)
        {
            entries = entries.Where(entry => entry.OccurredAtUtc <= to);
        }

        if (query.Reason is not null)
        {
            var reason = query.Reason;
            entries = entries.Where(entry => entry.Reason.Contains(reason));
        }

        var joined =
            from entry in entries
            join v in _db.ProductVariants.AsNoTracking() on entry.VariantId equals v.Id into variants
            from variant in variants.DefaultIfEmpty()
            join p in _db.Products.AsNoTracking() on entry.ProductId equals p.Id into products
            from product in products.DefaultIfEmpty()
            join o in _db.Orders.AsNoTracking() on entry.OrderId equals o.Id into orders
            from order in orders.DefaultIfEmpty()
            join u in _db.Users.AsNoTracking() on entry.ActorId equals u.Id into users
            from user in users.DefaultIfEmpty()
            select new { entry, variant, product, order, user };

        if (query.Search is not null)
        {
            var term = query.Search;
            var upper = term.ToUpperInvariant();

            // SKUs and order numbers are machine keys (binary collation): they are matched in upper case.
            joined = joined.Where(row =>
                (row.variant != null && row.variant.Sku.Contains(upper))
                || (row.order != null && row.order.OrderNumber.Contains(upper))
                || (row.product != null
                    && (row.product.Name.En.Contains(term) || row.product.Name.Ar.Contains(term))));
        }

        var total = await joined.CountAsync(cancellationToken);

        var rows = await joined
            .OrderByDescending(row => row.entry.OccurredAtUtc)
            .ThenByDescending(row => row.entry.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(row => new
            {
                row.entry.Id,
                row.entry.OccurredAtUtc,
                row.entry.ProductId,
                row.entry.VariantId,
                ProductNameEn = row.product != null ? row.product.Name.En : null,
                ProductNameAr = row.product != null ? row.product.Name.Ar : null,
                Sku = row.variant != null ? row.variant.Sku : null,
                row.entry.Delta,
                row.entry.PreviousStock,
                row.entry.NewStock,
                row.entry.Reason,
                row.entry.OrderId,
                OrderNumber = row.order != null ? row.order.OrderNumber : null,
                row.entry.ActorId,
                ActorEmail = row.user != null ? row.user.Email : null,
                ActorName = row.user != null ? row.user.FullName : null
            })
            .ToListAsync(cancellationToken);

        // One variant's history also says whether it adds up: where the variant stood before the oldest entry, and
        // the sum of everything recorded since.
        var netChange = 0;
        int? firstPreviousStock = null;
        if (query.VariantId is not null && total > 0)
        {
            netChange = await entries.SumAsync(entry => entry.Delta, cancellationToken);
            firstPreviousStock = await entries
                .OrderBy(entry => entry.OccurredAtUtc)
                .ThenBy(entry => entry.Id)
                .Select(entry => (int?)entry.PreviousStock)
                .FirstOrDefaultAsync(cancellationToken);
        }

        return new PagedStockLedgerDto(
            rows.Select(row => new StockLedgerEntryDto(
                    row.Id,
                    DateTime.SpecifyKind(row.OccurredAtUtc, DateTimeKind.Utc),
                    row.ProductId,
                    row.VariantId,
                    row.ProductNameEn ?? string.Empty,
                    row.ProductNameAr ?? string.Empty,
                    row.Sku ?? row.VariantId,
                    row.Delta,
                    row.PreviousStock,
                    row.NewStock,
                    row.Reason,
                    row.OrderId,
                    row.OrderNumber,
                    row.ActorId,
                    row.ActorEmail,
                    string.IsNullOrWhiteSpace(row.ActorName) ? null : row.ActorName))
                .ToList(),
            query.Page,
            query.PageSize,
            total,
            netChange,
            firstPreviousStock);
    }
}
