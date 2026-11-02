using LumaBeauty.Application.Common;

namespace LumaBeauty.Application.Checkout;

/// <summary>
/// The one place order/quote lines are validated and canonicalised (D-QTY): a quantity is a whole number
/// from 1 to 99 per line and per variant after merging. Invalid quantities are rejected, never clamped.
/// </summary>
internal static class CheckoutLines
{
    public const int MaxQuantity = 99;
    public const string QuantityMessage = "Quantity must be a whole number between 1 and 99.";

    /// <summary>
    /// Merges repeated variants into whole-number quantities. On failure returns the error to report:
    /// <see cref="ErrorCodes.InvalidQuantity"/> when any quantity is invalid, otherwise a validation error
    /// for the missing variant ids. Field paths use the request shape, e.g. <c>items[2].quantity</c>.
    /// </summary>
    public static bool TryMerge(
        IReadOnlyList<(string? VariantId, decimal Quantity)> lines,
        out Dictionary<string, int> merged,
        out AppError? error)
    {
        merged = new Dictionary<string, int>(StringComparer.Ordinal);
        var fields = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var quantityInvalid = false;

        for (var i = 0; i < lines.Count; i++)
        {
            var (variantId, quantity) = lines[i];

            if (string.IsNullOrWhiteSpace(variantId))
            {
                fields[$"items[{i}].variantId"] = new[] { "Variant is required." };
                continue;
            }

            if (quantity < 1 || quantity > MaxQuantity || quantity != decimal.Truncate(quantity))
            {
                fields[$"items[{i}].quantity"] = new[] { QuantityMessage };
                quantityInvalid = true;
                continue;
            }

            merged[variantId] = merged.GetValueOrDefault(variantId) + (int)quantity;
        }

        if (fields.Count == 0 && merged.Values.Any(total => total > MaxQuantity))
        {
            fields["items"] = new[] { QuantityMessage };
            quantityInvalid = true;
        }

        if (fields.Count == 0)
        {
            error = null;
            return true;
        }

        error = quantityInvalid
            ? new AppError(ErrorCodes.InvalidQuantity, "One or more quantities are invalid.", fields)
            : AppError.Validation(fields, "One or more items are invalid");
        return false;
    }
}
