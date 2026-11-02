using LumaBeauty.Application.Common;

namespace LumaBeauty.Application.Checkout;

/// <summary>Quantity binds as a decimal so a fractional value reaches validation and is rejected, not clamped.</summary>
public sealed record QuoteLineRequest(string? VariantId, decimal Quantity);

public sealed record QuoteCheckoutRequest(
    List<QuoteLineRequest>? Items,
    string? DiscountCode,
    string? Governorate);

public sealed record QuoteLineDto(
    string VariantId,
    string ProductId,
    LocalizedDto ProductName,
    string Brand,
    string VariantSku,
    LocalizedDto? ShadeName,
    string? ShadeHex,
    string? Size,
    decimal UnitPrice,
    int Quantity,
    decimal LineTotal,
    int AvailableStock,
    string Image);

public sealed record QuoteIssueDto(string Code, string Message, string? VariantId = null);

public sealed class CheckoutQuoteDto
{
    public List<QuoteLineDto> Lines { get; init; } = new();
    public decimal Subtotal { get; init; }
    public decimal DiscountAmount { get; init; }
    public string? AppliedDiscountCode { get; init; }
    public decimal DeliveryFee { get; init; }
    public decimal FreeDeliveryThreshold { get; init; }
    public decimal AmountNeededForFreeDelivery { get; init; }
    public decimal Total { get; init; }
    public string Currency { get; init; } = "EGP";
    public List<QuoteIssueDto> Issues { get; init; } = new();
}

public sealed record CheckoutQuoteResponse(CheckoutQuoteDto Quote, string QuoteToken, DateTime ExpiresAt);

public sealed record PlaceOrderLine(string? VariantId, decimal Quantity);

public sealed record PlaceOrderRequest(
    List<PlaceOrderLine>? Items,
    ShippingAddressDto? ShippingAddress,
    string? DiscountCode,
    string? CustomerEmail,
    string? QuoteToken);

public sealed record PlaceOrderResponse(OrderDto Order, bool IsDuplicate, string? GuestAccessHint);
