using System.Text.RegularExpressions;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Catalog;
using LumaBeauty.Domain.Common;

namespace LumaBeauty.Application.UseCases.Categories.Common;

internal static partial class CategoryRules
{
    public const int IdMaxLength = 64;
    public const int SlugMaxLength = 64;
    public const int NameMaxLength = 200;
    public const int DescriptionMaxLength = 500;
    public const int IconNameMaxLength = 64;
    public const int ImageUrlMaxLength = 500;

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex SlugShape();

    /// <summary>Icon names are lucide-react export names: PascalCase letters and digits ("Sparkles", "Gem", "Heart").</summary>
    [GeneratedRegex("^[A-Z][A-Za-z0-9]*$")]
    private static partial Regex IconNameShape();

    public static CategoryDto ToDto(Category category) => new(
        category.Id,
        category.Slug,
        new LocalizedDto(category.Name.En, category.Name.Ar),
        new LocalizedDto(category.Description.En, category.Description.Ar),
        category.IconName,
        category.ImageUrl,
        category.Active);

    /// <summary>Normalises a slug the way it is stored: trimmed, lower case.</summary>
    public static string NormalizeSlug(string? slug) => (slug ?? string.Empty).Trim().ToLowerInvariant();

    public sealed record Normalized(
        LocalizedText Name, LocalizedText Description, string IconName, string ImageUrl);

    /// <summary>
    /// The tidied values to store. Whether they are acceptable is
    /// <see cref="Validators.CreateCategoryCommandValidator"/>'s question, asked before the use case runs.
    /// </summary>
    public static Normalized Normalize(CategoryWriteDto input) => new(
        LocalizedText.Create(
            ReferenceDataRules.Tidy(input.Name?.En),
            ReferenceDataRules.Tidy(input.Name?.Ar)),
        LocalizedText.Create(
            (input.Description?.En ?? string.Empty).Trim(),
            (input.Description?.Ar ?? string.Empty).Trim()),
        (input.IconName ?? string.Empty).Trim(),
        (input.ImageUrl ?? string.Empty).Trim());

    /// <summary>Icon names are lucide-react export names: PascalCase letters and digits ("Sparkles", "Gem", "Heart").</summary>
    public static bool IsIconName(string value) => IconNameShape().IsMatch(value);

    /// <summary>Slugs are lower-case letters and digits, with single dashes between words.</summary>
    public static bool IsSlug(string value) => SlugShape().IsMatch(value);

    public static AppError SlugTaken(string slug) => AppError.Validation(
        new Dictionary<string, string[]> { ["slug"] = new[] { $"A category with the slug \"{slug}\" already exists." } },
        $"A category with the slug \"{slug}\" already exists.");
}
