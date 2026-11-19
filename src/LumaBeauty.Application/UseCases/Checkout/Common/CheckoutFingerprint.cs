using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LumaBeauty.Application.Checkout;
using LumaBeauty.Application.Common;

namespace LumaBeauty.Application.UseCases.Checkout.Common;

public static class CheckoutFingerprint
{
    public static string Compute(
        PlaceOrderRequest request, IReadOnlyDictionary<string, int> mergedItems, QuotePayload payload)
    {
        var items = mergedItems
            .Select(pair => new { variantId = pair.Key, quantity = pair.Value })
            .OrderBy(item => item.variantId, StringComparer.Ordinal)
            .ToList();

        var address = request.ShippingAddress;
        var canonical = new
        {
            items,
            coupon = string.IsNullOrWhiteSpace(request.DiscountCode)
                ? null
                : request.DiscountCode.Trim().ToUpperInvariant(),
            address = address is null ? null : new
            {
                fullName = address.FullName.Trim(),
                mobileNumber = address.MobileNumber.Trim(),
                governorate = address.Governorate.Trim(),
                city = address.City.Trim(),
                streetAddress = address.StreetAddress.Trim(),
                buildingApt = string.IsNullOrWhiteSpace(address.BuildingApt) ? null : address.BuildingApt.Trim(),
                deliveryNotes = string.IsNullOrWhiteSpace(address.DeliveryNotes) ? null : address.DeliveryNotes.Trim()
            },
            contact = string.IsNullOrWhiteSpace(request.CustomerEmail)
                ? null
                : request.CustomerEmail.Trim().ToLowerInvariant(),
            quote = new
            {
                lines = payload.Lines
                    .OrderBy(line => line.VariantId, StringComparer.Ordinal)
                    .Select(line => new { line.VariantId, line.Quantity, line.UnitPrice, line.LineTotal }),
                payload.Subtotal,
                payload.DiscountAmount,
                payload.AppliedDiscountCode,
                payload.DeliveryFee,
                payload.Total
            }
        };

        var json = JsonSerializer.Serialize(canonical);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }
}
