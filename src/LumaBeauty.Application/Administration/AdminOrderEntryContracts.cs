using LumaBeauty.Application.Common;

namespace LumaBeauty.Application.Administration;

public sealed record AdminOrderEntryLine(string? VariantId, decimal Quantity);

/// <summary>
/// What an administrator enters to place an order on a customer's behalf (a phone call, a message, someone at the
/// counter). There are no prices in it: the server prices the order.
/// </summary>
/// <param name="CustomerId">An existing customer account the order is placed for, or null for a customer without one.</param>
/// <param name="WaiveDeliveryFee">Charge no delivery fee (a courtesy, or the customer collects the order).</param>
/// <param name="Note">Recorded with the order's first status entry.</param>
public sealed record AdminOrderEntry(
    IReadOnlyList<AdminOrderEntryLine>? Items,
    ShippingAddressDto? ShippingAddress,
    string? CustomerId,
    string? DiscountCode,
    bool WaiveDeliveryFee,
    string? Note);

public sealed record AdminOrderEntryResult(OrderDto Order, bool IsReplay);
