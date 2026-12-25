using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;

namespace LumaBeauty.Application.UseCases.Competitors.Common;

internal static class CompetitorErrors
{
    public static AppError VariantNotFound() => AppError.Of(ErrorCodes.NotFound, "Variant not found");

    public static AppError NoLink() =>
        AppError.Of(ErrorCodes.NotFound, "This variant is not linked to a page of another shop yet.");

    public static AppError Changed() =>
        AppError.Of(
            ErrorCodes.ConcurrencyConflict,
            "The price was changed by someone else a moment ago. Reload the page and try again.");

    public static AppError? CheckAdjustments(decimal decrease, decimal increase) =>
        decrease is < 0 or > CompetitorPriceRules.MaxPrice || increase is < 0 or > CompetitorPriceRules.MaxPrice
            ? AppError.Validation(
                new Dictionary<string, string[]>
                {
                    ["decrease"] = decrease is < 0 or > CompetitorPriceRules.MaxPrice
                        ? new[] { $"The reduction must be between 0 and {CompetitorPriceRules.MaxPrice:N0}." }
                        : Array.Empty<string>(),
                    ["increase"] = increase is < 0 or > CompetitorPriceRules.MaxPrice
                        ? new[] { $"The increase must be between 0 and {CompetitorPriceRules.MaxPrice:N0}." }
                        : Array.Empty<string>()
                })
            : null;
}
