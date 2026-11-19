using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Catalog;

namespace LumaBeauty.Application.UseCases.Brands.Common;

internal static class BrandRules
{
    public const int IdMaxLength = 64;
    public const int SlugMaxLength = 48;
    public const int NameMaxLength = 200;
    public const int OriginMaxLength = 120;
    public const int LogoUrlMaxLength = 500;

    public static BrandDto ToDto(Brand brand) => new(brand.Id, brand.Slug, brand.Name, brand.Origin, brand.LogoUrl);

    /// <summary>
    /// The tidied values to store: trimmed, inner white space collapsed, an empty logo address turned into null.
    /// Whether those values are acceptable is <see cref="Validators.BrandWriteValidator"/>'s question, asked before
    /// the use case runs.
    /// </summary>
    public static (string Name, string Origin, string? LogoUrl) Normalize(BrandWriteDto input)
    {
        var name = ReferenceDataRules.Tidy(input.Name);
        var origin = ReferenceDataRules.Tidy(input.Origin);
        var logo = (input.LogoUrl ?? string.Empty).Trim();

        return (name, origin, logo.Length == 0 ? null : logo);
    }

    public static AppError NameTaken(string name) => AppError.Validation(
        new Dictionary<string, string[]> { ["name"] = new[] { $"A brand named \"{name}\" already exists." } },
        $"A brand named \"{name}\" already exists.");
}
