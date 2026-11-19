using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;

namespace LumaBeauty.Application.UseCases.Reports.Common;

internal static class ReportFilters
{
    public static string? Clean(string? id) => string.IsNullOrWhiteSpace(id) ? null : id.Trim();

    /// <summary>A failure when a filter names a category or brand that does not exist; null when the filters are fine.</summary>
    public static async Task<Result<T>?> ValidateAsync<T>(
        IReportReadQueries reads, string? categoryId, string? brandId, CancellationToken cancellationToken)
    {
        var category = Clean(categoryId);
        var brand = Clean(brandId);
        if (category is null && brand is null)
        {
            return null;
        }

        var options = await reads.GetFilterOptionsAsync(cancellationToken);
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);

        if (category is not null && options.Categories.All(option => option.Id != category))
        {
            errors["category"] = new[] { "That category does not exist." };
        }

        if (brand is not null && options.Brands.All(option => option.Id != brand))
        {
            errors["brand"] = new[] { "That brand does not exist." };
        }

        return errors.Count == 0 ? null : Result<T>.Fail(AppError.Validation(errors, "Choose a category and brand from the lists."));
    }
}
