using System.Linq.Expressions;
using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Orders;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.ReadQueries;

public sealed class OrderReadQueries : IOrderReadQueries
{
    private readonly ApplicationDbContext _db;

    public OrderReadQueries(ApplicationDbContext db) => _db = db;

    public async Task<OrderDto?> GetForViewerAsync(
        string orderId,
        string? customerId,
        string? guestSessionId,
        CancellationToken cancellationToken = default)
    {
        var query = _db.Orders.AsNoTracking().Where(order => order.Id == orderId);

        if (!string.IsNullOrEmpty(customerId) && !string.IsNullOrEmpty(guestSessionId))
        {
            query = query.Where(order => order.CustomerId == customerId || order.GuestSessionId == guestSessionId);
        }
        else if (!string.IsNullOrEmpty(customerId))
        {
            query = query.Where(order => order.CustomerId == customerId);
        }
        else if (!string.IsNullOrEmpty(guestSessionId))
        {
            query = query.Where(order => order.GuestSessionId == guestSessionId);
        }
        else
        {
            return null;
        }

        var row = await query.Select(OrderRow.Projection).FirstOrDefaultAsync(cancellationToken);
        return row is null ? null : Map(row);
    }

    public async Task<PagedOrdersDto> GetCustomerOrdersAsync(
        string customerId, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var query = _db.Orders.AsNoTracking().Where(order => order.CustomerId == customerId);
        var total = await query.CountAsync(cancellationToken);

        var rows = await query
            .OrderByDescending(order => order.CreatedAtUtc)
            .ThenByDescending(order => order.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(OrderRow.Projection)
            .ToListAsync(cancellationToken);

        return new PagedOrdersDto(
            rows.Select(Map).ToList(),
            page,
            pageSize,
            total,
            total == 0 ? 0 : (int)Math.Ceiling(total / (double)pageSize));
    }

    internal static OrderDto Map(OrderRow row) => new()
    {
        Id = row.Id,
        OrderNumber = row.OrderNumber,
        InvoiceNumber = row.InvoiceNumber,
        InvoiceIssuedAt = row.InvoiceIssuedAtUtc is { } issued ? Utc(issued) : null,
        CustomerId = row.CustomerId,
        CustomerEmail = row.CustomerEmail,
        ShippingAddress = new ShippingAddressDto(
            row.AddressFullName,
            row.AddressMobileNumber,
            row.AddressGovernorate,
            row.AddressCity,
            row.AddressStreetAddress,
            row.AddressBuildingApt,
            row.AddressDeliveryNotes),
        Items = row.Items.Select(item => new OrderItemDto(
                item.LineKey,
                item.ProductId,
                new LocalizedDto(item.ProductNameEn, item.ProductNameAr),
                item.Brand,
                item.VariantId,
                item.VariantSku,
                item.ShadeEn is null && item.ShadeAr is null
                    ? null
                    : new LocalizedDto(item.ShadeEn ?? string.Empty, item.ShadeAr ?? string.Empty),
                item.ShadeHex,
                item.Size,
                item.UnitPrice,
                item.Quantity,
                item.Image,
                item.StockAtPurchase))
            .ToList(),
        Subtotal = row.Subtotal,
        DiscountAmount = row.DiscountAmount,
        DiscountCode = row.DiscountCode,
        DeliveryFee = row.DeliveryFee,
        Total = row.Total,
        Currency = row.Currency,
        PaymentMethod = row.PaymentMethod,
        PaymentStatus = row.PaymentStatus.ToString(),
        PaymentCollectedAt = row.PaymentCollectedAtUtc is { } collected ? Utc(collected) : null,
        PaymentCollectedAmount = row.PaymentCollectedAmount,
        Status = row.Status.ToString(),
        StatusHistory = row.StatusHistory
            .Select(history => new StatusHistoryDto(history.Status.ToString(), Utc(history.ChangedAtUtc), history.Note))
            .ToList(),
        StockRestored = row.StockRestored,
        CreatedAt = Utc(row.CreatedAtUtc),
        UpdatedAt = Utc(row.UpdatedAtUtc)
    };

    private static DateTime Utc(DateTime value) =>
        value.Kind == DateTimeKind.Utc ? value : DateTime.SpecifyKind(value, DateTimeKind.Utc);

    internal sealed class OrderRow
    {
        public static readonly Expression<Func<Order, OrderRow>> Projection = order => new OrderRow
        {
            Id = order.Id,
            OrderNumber = order.OrderNumber,
            InvoiceNumber = order.Invoice != null ? order.Invoice.InvoiceNumber : null,
            InvoiceIssuedAtUtc = order.Invoice != null ? order.Invoice.IssuedAtUtc : null,
            CustomerId = order.CustomerId,
            CustomerEmail = order.CustomerEmail,
            AddressFullName = order.ShippingAddress.FullName,
            AddressMobileNumber = order.ShippingAddress.MobileNumber,
            AddressGovernorate = order.ShippingAddress.Governorate,
            AddressCity = order.ShippingAddress.City,
            AddressStreetAddress = order.ShippingAddress.StreetAddress,
            AddressBuildingApt = order.ShippingAddress.BuildingApt,
            AddressDeliveryNotes = order.ShippingAddress.DeliveryNotes,
            Subtotal = order.Subtotal,
            DiscountAmount = order.DiscountAmount,
            DiscountCode = order.DiscountCode,
            DeliveryFee = order.DeliveryFee,
            Total = order.Total,
            Currency = order.Currency,
            PaymentMethod = order.PaymentMethod,
            PaymentStatus = order.PaymentStatus,
            PaymentCollectedAtUtc = order.PaymentCollectedAtUtc,
            PaymentCollectedAmount = order.PaymentCollectedAmount,
            Status = order.Status,
            StockRestored = order.StockRestored,
            CreatedAtUtc = order.CreatedAtUtc,
            UpdatedAtUtc = order.UpdatedAtUtc,
            Items = order.Items
                .OrderBy(item => item.LineKey)
                .Select(item => new OrderItemRow
                {
                    LineKey = item.LineKey,
                    ProductId = item.ProductId,
                    ProductNameEn = item.ProductName.En,
                    ProductNameAr = item.ProductName.Ar,
                    Brand = item.Brand,
                    VariantId = item.VariantId,
                    VariantSku = item.VariantSku,
                    ShadeEn = item.ShadeName != null ? item.ShadeName.En : null,
                    ShadeAr = item.ShadeName != null ? item.ShadeName.Ar : null,
                    ShadeHex = item.ShadeHex,
                    Size = item.Size,
                    UnitPrice = item.UnitPrice,
                    Quantity = item.Quantity,
                    Image = item.Image,
                    StockAtPurchase = item.StockAtPurchase
                })
                .ToList(),
            StatusHistory = order.StatusHistory
                .OrderBy(history => history.ChangedAtUtc)
                .ThenBy(history => history.Id)
                .Select(history => new HistoryRow
                {
                    Status = history.Status,
                    ChangedAtUtc = history.ChangedAtUtc,
                    Note = history.Note
                })
                .ToList()
        };

        public string Id { get; set; } = string.Empty;
        public string OrderNumber { get; set; } = string.Empty;
        public string? InvoiceNumber { get; set; }
        public DateTime? InvoiceIssuedAtUtc { get; set; }
        public string? CustomerId { get; set; }
        public string? CustomerEmail { get; set; }
        public string AddressFullName { get; set; } = string.Empty;
        public string AddressMobileNumber { get; set; } = string.Empty;
        public string AddressGovernorate { get; set; } = string.Empty;
        public string AddressCity { get; set; } = string.Empty;
        public string AddressStreetAddress { get; set; } = string.Empty;
        public string? AddressBuildingApt { get; set; }
        public string? AddressDeliveryNotes { get; set; }
        public decimal Subtotal { get; set; }
        public decimal DiscountAmount { get; set; }
        public string? DiscountCode { get; set; }
        public decimal DeliveryFee { get; set; }
        public decimal Total { get; set; }
        public string Currency { get; set; } = "EGP";
        public string PaymentMethod { get; set; } = "cash_on_delivery";
        public PaymentStatus PaymentStatus { get; set; }
        public DateTime? PaymentCollectedAtUtc { get; set; }
        public decimal? PaymentCollectedAmount { get; set; }
        public FulfillmentStatus Status { get; set; }
        public bool StockRestored { get; set; }
        public DateTime CreatedAtUtc { get; set; }
        public DateTime UpdatedAtUtc { get; set; }
        public List<OrderItemRow> Items { get; set; } = new();
        public List<HistoryRow> StatusHistory { get; set; } = new();
    }

    internal sealed class OrderItemRow
    {
        public string LineKey { get; set; } = string.Empty;
        public string ProductId { get; set; } = string.Empty;
        public string ProductNameEn { get; set; } = string.Empty;
        public string ProductNameAr { get; set; } = string.Empty;
        public string Brand { get; set; } = string.Empty;
        public string VariantId { get; set; } = string.Empty;
        public string VariantSku { get; set; } = string.Empty;
        public string? ShadeEn { get; set; }
        public string? ShadeAr { get; set; }
        public string? ShadeHex { get; set; }
        public string? Size { get; set; }
        public decimal UnitPrice { get; set; }
        public int Quantity { get; set; }
        public string Image { get; set; } = string.Empty;
        public int StockAtPurchase { get; set; }
    }

    internal sealed class HistoryRow
    {
        public FulfillmentStatus Status { get; set; }
        public DateTime ChangedAtUtc { get; set; }
        public string? Note { get; set; }
    }
}
