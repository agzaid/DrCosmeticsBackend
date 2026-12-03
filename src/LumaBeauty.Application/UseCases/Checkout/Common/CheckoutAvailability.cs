using LumaBeauty.Application.Common;

namespace LumaBeauty.Application.UseCases.Checkout.Common;

/// <summary>
/// Finds the cart lines that can no longer be bought (variant deleted, archived or unpublished) and says which ones, so
/// the storefront can name them instead of only saying "one or more items".
/// </summary>
public static class CheckoutAvailability
{
    public const string UnavailableIdsKey = "unavailableVariantIds";

    /// <summary>Null when every requested variant can be bought.</summary>
    public static AppError? Check(IEnumerable<string> requestedVariantIds, IReadOnlyDictionary<string, CheckoutVariantInfo> byId)
    {
        var unavailable = requestedVariantIds
            .Where(id => !byId.TryGetValue(id, out var info) || !info.ProductPublished || !info.VariantActive)
            .ToList();

        if (unavailable.Count == 0)
        {
            return null;
        }

        var names = unavailable
            .Where(byId.ContainsKey)
            .Select(id => Label(byId[id]))
            .ToList();

        var message = names.Count > 0
            ? $"No longer available: {string.Join(", ", names)}."
            : "One or more items are no longer available.";

        return new AppError(
            ErrorCodes.ValidationFailed,
            message,
            new Dictionary<string, string[]> { ["items"] = new[] { message } },
            new Dictionary<string, object?> { [UnavailableIdsKey] = unavailable });
    }

    private static string Label(CheckoutVariantInfo info)
    {
        var variant = info.ShadeName?.En ?? info.Size;
        return string.IsNullOrWhiteSpace(variant) ? info.ProductName.En : $"{info.ProductName.En} ({variant})";
    }
}
