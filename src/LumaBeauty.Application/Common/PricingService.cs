using LumaBeauty.Domain.Promotions;

namespace LumaBeauty.Application.Common;

public sealed record PricingLineInput(string VariantId, decimal UnitPrice, int Quantity);

public sealed record PricingDiscount(
    string Code,
    DiscountType Type,
    decimal Value,
    decimal MinOrderAmount,
    decimal? MaxDiscount,
    DateTime ExpiryDateUtc,
    int UsageLimit,
    int CurrentUsage,
    bool IsActive);

public sealed record PricingResult(
    decimal Subtotal,
    decimal DiscountAmount,
    string? AppliedDiscountCode,
    decimal DeliveryFee,
    decimal FreeDeliveryThreshold,
    decimal AmountNeededForFreeDelivery,
    decimal Total);

/// <summary>
/// Authoritative port of the frontend rules in <c>src/utils/shopLogic.ts</c>.
/// Delivery is computed from the PRE-discount subtotal; no tax exists in this product.
/// </summary>
public static class PricingService
{
    public const decimal DefaultFreeShippingThreshold = 600m;
    public const decimal DefaultShippingFee = 50m;

    public static decimal Round2(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    public static PricingResult Calculate(
        IEnumerable<PricingLineInput> lines,
        PricingDiscount? discount,
        DateTime nowUtc,
        decimal freeShippingThreshold = DefaultFreeShippingThreshold,
        decimal standardShippingFee = DefaultShippingFee)
    {
        var subtotal = lines.Sum(line =>
            Math.Max(0m, line.UnitPrice) * Math.Max(0, line.Quantity));

        var discountAmount = 0m;
        string? appliedCode = null;

        if (discount is not null && discount.IsActive && subtotal >= discount.MinOrderAmount)
        {
            var expired = discount.ExpiryDateUtc <= nowUtc;
            var limitReached = discount.UsageLimit > 0 && discount.CurrentUsage >= discount.UsageLimit;

            if (!expired && !limitReached)
            {
                discountAmount = discount.Type switch
                {
                    DiscountType.Percentage => discount.MaxDiscount is { } cap
                        ? Math.Min(subtotal * discount.Value / 100m, cap)
                        : subtotal * discount.Value / 100m,
                    DiscountType.Fixed => Math.Min(discount.Value, subtotal),
                    _ => 0m
                };
                appliedCode = discount.Code;
            }
        }

        discountAmount = Round2(discountAmount);

        var deliveryFee = subtotal == 0m
            ? 0m
            : subtotal >= freeShippingThreshold ? 0m : standardShippingFee;

        var amountNeededForFreeDelivery = subtotal == 0m
            ? freeShippingThreshold
            : Math.Max(0m, freeShippingThreshold - subtotal);

        var total = Math.Max(0m, subtotal - discountAmount + deliveryFee);

        return new PricingResult(
            Round2(subtotal),
            discountAmount,
            appliedCode,
            deliveryFee,
            freeShippingThreshold,
            Round2(amountNeededForFreeDelivery),
            Round2(total));
    }
}
