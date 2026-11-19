using LumaBeauty.Application.Administration;

namespace LumaBeauty.Application.UseCases.Discounts.Common;

/// <summary>The rules a coupon's terms must satisfy, shared by creating and editing one.</summary>
internal static class DiscountTerms
{
    public static string NormalizeType(string? type) => (type ?? string.Empty).Trim().ToLowerInvariant();

    /// <param name="requireFutureExpiry">
    /// Creating a coupon, or leaving one active, needs an expiry in the future. An inactive coupon may keep an old one.
    /// </param>
    public static Dictionary<string, string[]> Validate(DiscountWriteDto input, DateTime nowUtc, bool requireFutureExpiry)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var type = NormalizeType(input.Type);

        if (type is not ("percentage" or "fixed"))
        {
            errors["type"] = new[] { "Type must be 'percentage' or 'fixed'" };
        }

        if (input.Value <= 0)
        {
            errors["value"] = new[] { "Value must be greater than zero" };
        }

        if (type == "percentage" && input.Value > 100)
        {
            errors["value"] = new[] { "Percentage cannot exceed 100" };
        }

        if (input.MinOrderAmount < 0)
        {
            errors["minOrderAmount"] = new[] { "Minimum order amount cannot be negative" };
        }

        if (input.MaxDiscount is < 0)
        {
            errors["maxDiscount"] = new[] { "Maximum discount cannot be negative" };
        }

        if (input.UsageLimit < 0)
        {
            errors["usageLimit"] = new[] { "Usage limit cannot be negative" };
        }

        if (requireFutureExpiry && input.ExpiryDate <= nowUtc)
        {
            errors["expiryDate"] = new[] { "Expiry date must be in the future" };
        }

        return errors;
    }
}
