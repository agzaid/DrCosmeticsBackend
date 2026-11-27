using LumaBeauty.Domain.Common;

namespace LumaBeauty.Domain.Orders;

public enum FulfillmentStatus
{
    Pending,
    Confirmed,
    Shipped,
    OutForDelivery,
    Delivered,
    Cancelled
}

public enum PaymentStatus
{
    Unpaid,
    Collected
}

public enum OrderOrigin
{
    Customer,
    Guest,
    LegacyImport,

    /// <summary>Entered by an administrator on behalf of a customer (a phone call, a message, someone at the counter).</summary>
    Admin
}

public static class FulfillmentTransitions
{
    /// <summary>
    /// Pending → Confirmed|Cancelled · Confirmed → Shipped|Cancelled · Shipped → OutForDelivery ·
    /// OutForDelivery → Delivered. Delivered and Cancelled are terminal; un-cancel is deliberately not allowed.
    /// </summary>
    public static bool CanTransition(FulfillmentStatus from, FulfillmentStatus to) => from switch
    {
        FulfillmentStatus.Pending => to is FulfillmentStatus.Confirmed or FulfillmentStatus.Cancelled,
        FulfillmentStatus.Confirmed => to is FulfillmentStatus.Shipped or FulfillmentStatus.Cancelled,
        FulfillmentStatus.Shipped => to is FulfillmentStatus.OutForDelivery,
        FulfillmentStatus.OutForDelivery => to is FulfillmentStatus.Delivered,
        _ => false
    };
}

public sealed class Order
{
    public string Id { get; set; } = string.Empty;
    public string OrderNumber { get; set; } = string.Empty;

    public string? CustomerId { get; set; }
    public string? CustomerEmail { get; set; }
    public string? GuestSessionId { get; set; }
    public OrderOrigin Origin { get; set; } = OrderOrigin.Customer;

    public ShippingAddress ShippingAddress { get; set; } = ShippingAddress.Empty;

    public decimal Subtotal { get; set; }
    public decimal DiscountAmount { get; set; }
    public string? DiscountCode { get; set; }
    public decimal DeliveryFee { get; set; }
    public decimal Total { get; set; }
    public string Currency { get; set; } = "EGP";

    public string PaymentMethod { get; set; } = "cash_on_delivery";
    public PaymentStatus PaymentStatus { get; set; } = PaymentStatus.Unpaid;
    public DateTime? PaymentCollectedAtUtc { get; set; }
    public string? PaymentCollectedBy { get; set; }
    public decimal? PaymentCollectedAmount { get; set; }

    public FulfillmentStatus Status { get; set; } = FulfillmentStatus.Pending;
    public bool StockRestored { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public byte[] RowVersion { get; set; } = Array.Empty<byte>();

    public List<OrderItem> Items { get; set; } = new();
    public List<OrderStatusHistory> StatusHistory { get; set; } = new();
    public Invoice? Invoice { get; set; }
}

/// <summary>
/// The invoice issued for an order. Issued once, on first request, and never changes afterwards, so the number
/// printed today is the number found tomorrow. At most one invoice exists per order.
/// </summary>
public sealed class Invoice
{
    public string Id { get; set; } = string.Empty;
    public string OrderId { get; set; } = string.Empty;

    /// <summary>Sequential display number, e.g. <c>INV-000042</c>. Unique.</summary>
    public string InvoiceNumber { get; set; } = string.Empty;

    public DateTime IssuedAtUtc { get; set; }

    public Order? Order { get; set; }
}

public sealed class OrderItem
{
    /// <summary>Database identity; unique across all orders.</summary>
    public string Id { get; set; } = string.Empty;
    public string OrderId { get; set; } = string.Empty;

    /// <summary>Stable display key used by the client: <c>{productId}_{variantId}</c>.</summary>
    public string LineKey { get; set; } = string.Empty;

    public string ProductId { get; set; } = string.Empty;
    public LocalizedText ProductName { get; set; } = LocalizedText.Empty;
    public string Brand { get; set; } = string.Empty;

    public string VariantId { get; set; } = string.Empty;
    public string VariantSku { get; set; } = string.Empty;
    public LocalizedText? ShadeName { get; set; }
    public string? ShadeHex { get; set; }
    public string? Size { get; set; }

    public decimal UnitPrice { get; set; }
    public int Quantity { get; set; }
    public string Image { get; set; } = string.Empty;

    /// <summary>Availability at purchase time, surfaced as <c>stock</c> in the order snapshot.</summary>
    public int StockAtPurchase { get; set; }

    public Order? Order { get; set; }
}

public sealed class OrderStatusHistory
{
    public long Id { get; set; }
    public string OrderId { get; set; } = string.Empty;
    public FulfillmentStatus Status { get; set; }
    public DateTime ChangedAtUtc { get; set; }
    public string? Note { get; set; }

    public Order? Order { get; set; }
}
