using System.ComponentModel.DataAnnotations;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace LumaBeauty.Api.Areas.Admin.Models.Products;

/// <summary>The values the product form offers. They are the ones the storefront filters on and the handlers accept.</summary>
public static class ProductOptions
{
    public static readonly IReadOnlyList<string> SkinTypes = new[] { "all", "dry", "oily", "combination", "sensitive" };

    public static readonly IReadOnlyList<string> Finishes = new[] { "matte", "dewy", "radiant", "satin", "natural" };

    public static readonly IReadOnlyList<string> Coverages = new[] { "sheer", "medium", "full" };

    /// <summary>The shade families of the storefront's filter chips.</summary>
    public static readonly IReadOnlyList<string> ShadeFamilies = new[] { "Nude", "Pink", "Berry", "Coral", "Red" };

    public static readonly IReadOnlyList<string> Statuses = new[] { "published", "archived" };

    public static string Label(string value) =>
        value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..];
}

public sealed class LocalizedForm
{
    public string? En { get; set; }

    public string? Ar { get; set; }

    public LocalizedDto ToDto() => new(En?.Trim() ?? string.Empty, Ar?.Trim() ?? string.Empty);

    public static LocalizedForm From(LocalizedDto? text) => new() { En = text?.En, Ar = text?.Ar };
}

/// <summary>One row of the variants table.</summary>
public sealed class VariantForm
{
    /// <summary>The identity of a variant that already exists; empty for a row added on this form.</summary>
    public string? Id { get; set; }

    [Required(ErrorMessage = "Enter a SKU.")]
    [StringLength(64, ErrorMessage = "A SKU is at most 64 characters.")]
    public string? Sku { get; set; }

    public LocalizedForm? ShadeName { get; set; } = new();

    [RegularExpression("^#[0-9a-fA-F]{6}$", ErrorMessage = "Use a colour such as #BD6B73.")]
    public string? ShadeHex { get; set; }

    [StringLength(64, ErrorMessage = "A size is at most 64 characters.")]
    public string? Size { get; set; }

    [Required(ErrorMessage = "Enter the price.")]
    [Range(0, 1_000_000, ErrorMessage = "The price must be between 0 and 1,000,000.")]
    public decimal? Price { get; set; }

    /// <summary>The opening stock of a NEW variant. For an existing one the posted value is ignored: stock moves through Inventory.</summary>
    [Range(0, 1_000_000, ErrorMessage = "Stock must be between 0 and 1,000,000.")]
    public int? Stock { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>What the shelf holds now (existing variants only). Shown, never posted.</summary>
    [BindNever]
    public int? CurrentStock { get; set; }

    public bool IsExisting => !string.IsNullOrEmpty(Id);

    public VariantWriteDto ToWriteDto(int stock) => new(
        string.IsNullOrWhiteSpace(Id) ? null : Id,
        Sku,
        ToShadeName(),
        string.IsNullOrWhiteSpace(ShadeHex) ? null : ShadeHex.Trim(),
        Size,
        Price ?? 0m,
        stock,
        IsActive);

    private LocalizedDto? ToShadeName()
    {
        var shade = ShadeName?.ToDto();
        return shade is null || (shade.En.Length == 0 && shade.Ar.Length == 0) ? null : shade;
    }

    public static VariantForm From(VariantDto variant) => new()
    {
        Id = variant.Id,
        Sku = variant.Sku,
        ShadeName = LocalizedForm.From(variant.ShadeName),
        ShadeHex = variant.ShadeHex,
        Size = variant.Size,
        Price = variant.Price,
        Stock = variant.Stock,
        CurrentStock = variant.Stock,
        IsActive = variant.IsActive
    };
}

/// <summary>
/// The product form, for creating and for editing. Rating and review count are not on it: nothing in the store collects
/// reviews, so a new product starts at zero and an edit keeps what is stored.
/// </summary>
public sealed class ProductForm : IValidatableObject
{
    public LocalizedForm? Name { get; set; } = new();

    /// <summary>The brand's key, not its name: that is what a product is saved against.</summary>
    [Display(Name = "Brand")]
    [Required(ErrorMessage = "Choose a brand.")]
    public string? BrandId { get; set; }

    /// <summary>The category's key, not its slug.</summary>
    [Display(Name = "Category")]
    [Required(ErrorMessage = "Choose a category.")]
    public string? CategoryId { get; set; }

    [StringLength(120, ErrorMessage = "A sub-category is at most 120 characters.")]
    public string? SubCategory { get; set; }

    public LocalizedForm? Description { get; set; } = new();

    public LocalizedForm? Ingredients { get; set; } = new();

    public LocalizedForm? HowToUse { get; set; } = new();

    [Required(ErrorMessage = "Enter the price.")]
    [Range(0, 1_000_000, ErrorMessage = "The price must be between 0 and 1,000,000.")]
    public decimal? Price { get; set; }

    [Range(0, 1_000_000, ErrorMessage = "The original price must be between 0 and 1,000,000.")]
    public decimal? OriginalPrice { get; set; }

    public List<string?> Images { get; set; } = new();

    public List<string> SkinType { get; set; } = new();

    public string? Finish { get; set; }

    public string? Coverage { get; set; }

    [StringLength(64, ErrorMessage = "A shade family is at most 64 characters.")]
    public string? ShadeFamily { get; set; }

    public bool IsFeatured { get; set; }

    public bool IsNewArrival { get; set; }

    public bool IsBestSeller { get; set; }

    public string? Status { get; set; } = "published";

    public List<VariantForm> Variants { get; set; } = new();

    /// <summary>The image URLs worth keeping, in order (blank rows dropped).</summary>
    public List<string> ImageUrls() =>
        Images.Where(url => !string.IsNullOrWhiteSpace(url)).Select(url => url!.Trim()).ToList();

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        var errors = new List<ValidationResult>();

        void TooLong(string? value, int max, string member, string label)
        {
            if (value is not null && value.Length > max)
            {
                errors.Add(new ValidationResult($"{label} is at most {max} characters.", new[] { member }));
            }
        }

        TooLong(Name?.En, 200, "Name.En", "The English name");
        TooLong(Name?.Ar, 200, "Name.Ar", "The Arabic name");
        foreach (var (text, label, path) in new[]
                 {
                     (Description, "description", nameof(Description)),
                     (Ingredients, "ingredients", nameof(Ingredients)),
                     (HowToUse, "how to use", nameof(HowToUse))
                 })
        {
            TooLong(text?.En, 2000, path + ".En", $"The English {label}");
            TooLong(text?.Ar, 2000, path + ".Ar", $"The Arabic {label}");
        }

        for (var i = 0; i < Variants.Count; i++)
        {
            TooLong(Variants[i].ShadeName?.En, 120, $"Variants[{i}].ShadeName.En", "The English shade");
            TooLong(Variants[i].ShadeName?.Ar, 120, $"Variants[{i}].ShadeName.Ar", "The Arabic shade");
        }

        for (var i = 0; i < Images.Count; i++)
        {
            var url = Images[i]?.Trim();
            if (string.IsNullOrEmpty(url))
            {
                continue;
            }

            if (url.Length > 500)
            {
                errors.Add(new ValidationResult("An image address is at most 500 characters.", new[] { $"Images[{i}]" }));
            }
            else if (!IsImageAddress(url))
            {
                errors.Add(new ValidationResult(
                    "Use a full http(s) address or a /media/ path.", new[] { $"Images[{i}]" }));
            }
        }

        if (SkinType.Any(value => !ProductOptions.SkinTypes.Contains(value, StringComparer.Ordinal)))
        {
            errors.Add(new ValidationResult("Choose skin types from the list.", new[] { nameof(SkinType) }));
        }

        if (!string.IsNullOrEmpty(Status) && !ProductOptions.Statuses.Contains(Status, StringComparer.Ordinal))
        {
            errors.Add(new ValidationResult("Choose a status.", new[] { nameof(Status) }));
        }

        return errors;
    }

    private static bool IsImageAddress(string url) =>
        url.StartsWith("/media/", StringComparison.Ordinal)
        || (Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps));

    public static ProductForm From(ProductDto product) => new()
    {
        Name = LocalizedForm.From(product.Name),
        BrandId = product.BrandId,
        CategoryId = product.CategoryId,
        SubCategory = product.SubCategory,
        Description = LocalizedForm.From(product.Description),
        Ingredients = LocalizedForm.From(product.Ingredients),
        HowToUse = LocalizedForm.From(product.HowToUse),
        Price = product.Price,
        OriginalPrice = product.OriginalPrice,
        Images = product.Images.Cast<string?>().ToList(),
        SkinType = product.SkinType ?? new List<string>(),
        Finish = product.Finish,
        Coverage = product.Coverage,
        ShadeFamily = product.ShadeFamily,
        IsFeatured = product.IsFeatured,
        IsNewArrival = product.IsNewArrival,
        IsBestSeller = product.IsBestSeller,
        Status = product.Status,
        Variants = product.Variants.Select(VariantForm.From).ToList()
    };
}

/// <summary>A list row.</summary>
/// <param name="CategoryName">The category's English name, looked up by the product's category key.</param>
public sealed record ProductRow(ProductDto Product, string CategoryName)
{
    public const int LowStock = 5;

    public bool IsArchived => Product.Status == "archived";

    public string? Thumbnail => Product.Images.FirstOrDefault();

    public decimal FromPrice =>
        Product.Variants.Where(variant => variant.IsActive).Select(variant => (decimal?)variant.Price).Min()
        ?? Product.Price;

    public int TotalStock => Product.Variants.Sum(variant => variant.Stock);

    public bool HasLowStock => Product.Variants.Any(variant => variant.Stock <= LowStock);
}

/// <summary>The list's filters. <paramref name="Category"/> and <paramref name="Brand"/> are slugs: they travel in the query string.</summary>
public sealed record ProductFilter(string? Search, string Status, string? Category, string? Brand, string Sort);

public sealed record ProductIndexModel(
    IReadOnlyList<ProductRow> Rows,
    ProductFilter Filter,
    int Page,
    int PageSize,
    int Total,
    IReadOnlyList<BrandDto> Brands,
    IReadOnlyList<CategoryDto> Categories);

/// <summary>What the create/edit pages render around the form.</summary>
public sealed class ProductEditorModel
{
    public ProductEditorModel(
        ProductForm form,
        IReadOnlyList<BrandDto> brands,
        IReadOnlyList<CategoryDto> categories,
        ProductDto? existing)
    {
        Form = form;
        Brands = brands;
        Categories = categories;
        Existing = existing;
    }

    public ProductForm Form { get; }

    public IReadOnlyList<BrandDto> Brands { get; }

    public IReadOnlyList<CategoryDto> Categories { get; }

    /// <summary>The stored product when editing; null when creating.</summary>
    public ProductDto? Existing { get; }

    public bool IsEditing => Existing is not null;
}
