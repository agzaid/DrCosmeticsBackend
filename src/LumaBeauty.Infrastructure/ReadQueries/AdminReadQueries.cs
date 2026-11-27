using LumaBeauty.Application.Common;
using LumaBeauty.Application.UseCases.Orders.Queries.GetAdminOrders;
using LumaBeauty.Domain.Orders;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.ReadQueries;

public sealed class AdminOrderReadQueries : IAdminOrderReadQueries
{
    private readonly ApplicationDbContext _db;

    public AdminOrderReadQueries(ApplicationDbContext db) => _db = db;

    public async Task<OrderDto?> GetByIdAsync(string orderId, CancellationToken cancellationToken = default)
    {
        var row = await _db.Orders
            .AsNoTracking()
            .Where(order => order.Id == orderId)
            .Select(OrderReadQueries.OrderRow.Projection)
            .FirstOrDefaultAsync(cancellationToken);

        return row is null ? null : OrderReadQueries.Map(row);
    }

    public async Task<PagedOrdersDto> SearchAsync(
        GetAdminOrdersQuery query, CancellationToken cancellationToken = default)
    {
        var orders = _db.Orders.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(query.Status)
            && query.Status != "all"
            && Enum.TryParse<FulfillmentStatus>(query.Status, true, out var status))
        {
            orders = orders.Where(order => order.Status == status);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            var lower = term.ToLowerInvariant();

            orders = orders.Where(order =>
                order.OrderNumber.ToLower().Contains(lower)
                || (order.Invoice != null && order.Invoice.InvoiceNumber.ToLower().Contains(lower))
                || order.ShippingAddress.FullName.Contains(term)
                || order.ShippingAddress.MobileNumber.Contains(term));
        }

        var total = await orders.CountAsync(cancellationToken);

        var rows = await orders
            .OrderByDescending(order => order.CreatedAtUtc)
            .ThenByDescending(order => order.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(OrderReadQueries.OrderRow.Projection)
            .ToListAsync(cancellationToken);

        return new PagedOrdersDto(
            rows.Select(OrderReadQueries.Map).ToList(),
            query.Page,
            query.PageSize,
            total,
            total == 0 ? 0 : (int)Math.Ceiling(total / (double)query.PageSize));
    }
}

public sealed class AdminMetricsQueries : IAdminMetricsQueries
{
    private readonly ApplicationDbContext _db;

    public AdminMetricsQueries(ApplicationDbContext db) => _db = db;

    public async Task<AdminMetricsDto> GetAsync(CancellationToken cancellationToken = default)
    {
        var statusCounts = await _db.Orders
            .AsNoTracking()
            .GroupBy(order => order.Status)
            .Select(group => new { Status = group.Key, Count = group.Count() })
            .ToListAsync(cancellationToken);

        var totalOrders = await _db.Orders.CountAsync(cancellationToken);

        var nonCancelledOrders = await _db.Orders
            .AsNoTracking()
            .CountAsync(order => order.Status != FulfillmentStatus.Cancelled, cancellationToken);

        var totalSales = await _db.Orders
            .AsNoTracking()
            .Where(order => order.Status != FulfillmentStatus.Cancelled)
            .SumAsync(order => (decimal?)order.Total, cancellationToken) ?? 0m;

        var collectedRevenue = await _db.Orders
            .AsNoTracking()
            .Where(order => order.PaymentStatus == PaymentStatus.Collected)
            .SumAsync(order => (decimal?)order.Total, cancellationToken) ?? 0m;

        var totalProducts = await _db.Products
            .AsNoTracking()
            .CountAsync(product => product.Status != Domain.Catalog.ProductStatus.Archived, cancellationToken);

        var lowStockRows = await _db.ProductVariants
            .AsNoTracking()
            .Where(variant =>
                variant.IsActive
                && variant.Stock > 0
                && variant.Stock <= 5
                && variant.Product!.Status != Domain.Catalog.ProductStatus.Archived)
            .OrderBy(variant => variant.Stock)
            .ThenBy(variant => variant.Sku)
            .Select(variant => new
            {
                variant.ProductId,
                ProductNameEn = variant.Product!.Name.En,
                ProductNameAr = variant.Product!.Name.Ar,
                variant.Sku,
                ShadeEn = variant.ShadeName != null ? variant.ShadeName.En : null,
                ShadeAr = variant.ShadeName != null ? variant.ShadeName.Ar : null,
                variant.Size,
                variant.Stock
            })
            .ToListAsync(cancellationToken);

        var ordersByStatus = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            [nameof(FulfillmentStatus.Pending)] = 0,
            [nameof(FulfillmentStatus.Confirmed)] = 0,
            [nameof(FulfillmentStatus.Shipped)] = 0,
            [nameof(FulfillmentStatus.OutForDelivery)] = 0,
            [nameof(FulfillmentStatus.Delivered)] = 0,
            [nameof(FulfillmentStatus.Cancelled)] = 0
        };

        foreach (var entry in statusCounts)
        {
            ordersByStatus[entry.Status.ToString()] = entry.Count;
        }

        return new AdminMetricsDto
        {
            TotalSales = Math.Round(totalSales, 2, MidpointRounding.AwayFromZero),
            TotalOrders = totalOrders,
            AverageOrderValue = nonCancelledOrders == 0
                ? 0m
                : Math.Round(totalSales / nonCancelledOrders, 2, MidpointRounding.AwayFromZero),
            OrdersByStatus = ordersByStatus,
            LowStockCount = lowStockRows.Count,
            TotalProducts = totalProducts,
            CollectedRevenue = Math.Round(collectedRevenue, 2, MidpointRounding.AwayFromZero),
            LowStockItems = lowStockRows.Select(row => new LowStockItemDto(
                    row.ProductId,
                    new LocalizedDto(row.ProductNameEn, row.ProductNameAr),
                    row.Sku,
                    row.ShadeEn is null && row.ShadeAr is null
                        ? null
                        : new LocalizedDto(row.ShadeEn ?? string.Empty, row.ShadeAr ?? string.Empty),
                    row.Size,
                    row.Stock))
                .ToList()
        };
    }
}
