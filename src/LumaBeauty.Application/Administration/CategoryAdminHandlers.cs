using System.Text.RegularExpressions;
using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Catalog;
using LumaBeauty.Domain.Common;

namespace LumaBeauty.Application.Administration;

internal static partial class CategoryRules
{
    public const int IdMaxLength = 64;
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
        new LocalizedDto(category.Name.En, category.Name.Ar),
        new LocalizedDto(category.Description.En, category.Description.Ar),
        category.IconName,
        category.ImageUrl);

    /// <summary>Normalises a slug the way it is stored: trimmed, lower case.</summary>
    public static string NormalizeId(string? id) => (id ?? string.Empty).Trim().ToLowerInvariant();

    public sealed record Checked(
        LocalizedText Name, LocalizedText Description, string IconName, string ImageUrl, Dictionary<string, string[]> Errors);

    /// <summary>The tidied values to store, or the problems (keyed by field, as the form names them). The slug is checked apart.</summary>
    public static Checked Check(CategoryWriteDto input)
    {
        var errors = new Dictionary<string, string[]>();

        var nameEn = ReferenceDataRules.Tidy(input.Name?.En);
        var nameAr = ReferenceDataRules.Tidy(input.Name?.Ar);
        RequireText(errors, "name.en", "English name", nameEn, NameMaxLength);
        RequireText(errors, "name.ar", "Arabic name", nameAr, NameMaxLength);

        var descriptionEn = (input.Description?.En ?? string.Empty).Trim();
        var descriptionAr = (input.Description?.Ar ?? string.Empty).Trim();
        if (descriptionEn.Length > DescriptionMaxLength)
        {
            errors["description.en"] = new[] { $"The English description is at most {DescriptionMaxLength} characters." };
        }

        if (descriptionAr.Length > DescriptionMaxLength)
        {
            errors["description.ar"] = new[] { $"The Arabic description is at most {DescriptionMaxLength} characters." };
        }

        var icon = (input.IconName ?? string.Empty).Trim();
        if (icon.Length == 0)
        {
            errors["iconName"] = new[] { "Enter the icon name." };
        }
        else if (icon.Length > IconNameMaxLength || !IconNameShape().IsMatch(icon))
        {
            errors["iconName"] = new[]
            {
                $"Use a lucide-react icon name: letters and digits starting with a capital, at most {IconNameMaxLength} characters (for example Sparkles)."
            };
        }

        var image = (input.ImageUrl ?? string.Empty).Trim();
        if (image.Length == 0)
        {
            errors["imageUrl"] = new[] { "Upload an image or paste its address." };
        }
        else if (image.Length > ImageUrlMaxLength)
        {
            errors["imageUrl"] = new[] { $"The image address is at most {ImageUrlMaxLength} characters." };
        }
        else if (!ReferenceDataRules.IsImageReference(image))
        {
            errors["imageUrl"] = new[] { "Use an uploaded image or a full http(s) address." };
        }

        return new Checked(
            LocalizedText.Create(nameEn, nameAr), LocalizedText.Create(descriptionEn, descriptionAr), icon, image, errors);
    }

    /// <summary>Checks a new category's slug; null when it is fine.</summary>
    public static string? CheckId(string id)
    {
        if (id.Length == 0)
        {
            return "Enter the category's address name (slug).";
        }

        if (id.Length > IdMaxLength)
        {
            return $"The slug is at most {IdMaxLength} characters.";
        }

        if (!SlugShape().IsMatch(id))
        {
            return "Use lower-case letters and digits, with single dashes between words.";
        }

        return id == ReferenceDataRules.ReservedId
            ? $"\"{id}\" is reserved by the storefront (it means every category). Choose another slug."
            : null;
    }

    public static AppError IdTaken(string id) => AppError.Validation(
        new Dictionary<string, string[]> { ["slug"] = new[] { $"A category with the slug \"{id}\" already exists." } },
        $"A category with the slug \"{id}\" already exists.");

    private static void RequireText(
        Dictionary<string, string[]> errors, string field, string label, string value, int maxLength)
    {
        if (value.Length == 0)
        {
            errors[field] = new[] { $"Enter the {label}." };
        }
        else if (value.Length > maxLength)
        {
            errors[field] = new[] { $"The {label} is at most {maxLength} characters." };
        }
    }
}

public sealed class GetCategoriesAdminQueryHandler
{
    private readonly ICategoryAdminReadQueries _reads;

    public GetCategoriesAdminQueryHandler(ICategoryAdminReadQueries reads) => _reads = reads;

    public Task<IReadOnlyList<CategoryAdminDto>> HandleAsync(CancellationToken cancellationToken = default) =>
        _reads.GetCategoriesAsync(cancellationToken);
}

public sealed class GetCategoryAdminQueryHandler
{
    private readonly ICategoryAdminReadQueries _reads;

    public GetCategoryAdminQueryHandler(ICategoryAdminReadQueries reads) => _reads = reads;

    public async Task<Result<CategoryAdminDto>> HandleAsync(string id, CancellationToken cancellationToken = default)
    {
        var category = await _reads.FindCategoryAsync(CategoryRules.NormalizeId(id), cancellationToken);
        return category is null
            ? Result<CategoryAdminDto>.Fail(AppError.Of(ErrorCodes.NotFound, "Category not found"))
            : Result<CategoryAdminDto>.Ok(category);
    }
}

/// <summary>
/// Creates a category. The slug is chosen by the administrator, stored lower-case and never changes afterwards: products
/// and storefront links refer to it. A new category goes to the end of the storefront's list.
/// </summary>
public sealed class CreateCategoryCommandHandler
{
    private readonly ICategoryRepository _categories;

    public CreateCategoryCommandHandler(ICategoryRepository categories) => _categories = categories;

    public async Task<Result<CategoryDto>> HandleAsync(
        CategoryWriteDto input, CancellationToken cancellationToken = default)
    {
        var id = CategoryRules.NormalizeId(input.Id);
        var checkedInput = CategoryRules.Check(input);
        var errors = checkedInput.Errors;
        if (CategoryRules.CheckId(id) is { } idProblem)
        {
            errors["slug"] = new[] { idProblem };
        }

        if (errors.Count > 0)
        {
            return Result<CategoryDto>.Fail(AppError.Validation(errors, "Please correct the highlighted fields"));
        }

        if (await _categories.IdInUseAsync(id, cancellationToken))
        {
            return Result<CategoryDto>.Fail(CategoryRules.IdTaken(id));
        }

        var category = new Category
        {
            Id = id,
            Name = checkedInput.Name,
            Description = checkedInput.Description,
            IconName = checkedInput.IconName,
            ImageUrl = checkedInput.ImageUrl,
            SortOrder = await _categories.NextSortOrderAsync(cancellationToken)
        };

        return await _categories.TryAddAsync(category, cancellationToken)
            ? Result<CategoryDto>.Ok(CategoryRules.ToDto(category))
            : Result<CategoryDto>.Fail(CategoryRules.IdTaken(id));
    }
}

/// <summary>Changes a category's names, descriptions, icon and image. Its slug (<c>input.Id</c> is ignored) and its place in the list stay.</summary>
public sealed class UpdateCategoryCommandHandler
{
    private readonly ICategoryRepository _categories;
    private readonly IUnitOfWork _unitOfWork;

    public UpdateCategoryCommandHandler(ICategoryRepository categories, IUnitOfWork unitOfWork)
    {
        _categories = categories;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<CategoryDto>> HandleAsync(
        string id, CategoryWriteDto input, CancellationToken cancellationToken = default)
    {
        var category = await _categories.GetForUpdateAsync(CategoryRules.NormalizeId(id), cancellationToken);
        if (category is null)
        {
            return Result<CategoryDto>.Fail(AppError.Of(ErrorCodes.NotFound, "Category not found"));
        }

        var checkedInput = CategoryRules.Check(input);
        if (checkedInput.Errors.Count > 0)
        {
            return Result<CategoryDto>.Fail(
                AppError.Validation(checkedInput.Errors, "Please correct the highlighted fields"));
        }

        category.Name = checkedInput.Name;
        category.Description = checkedInput.Description;
        category.IconName = checkedInput.IconName;
        category.ImageUrl = checkedInput.ImageUrl;

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<CategoryDto>.Ok(CategoryRules.ToDto(category));
    }
}

/// <summary>
/// Deletes a category nobody uses. A category with products (published or archived) is refused with the number of
/// products in the way: deleting it would orphan them, and the database would refuse it as well.
/// </summary>
public sealed class DeleteCategoryCommandHandler
{
    public const string InUseCode = "CategoryInUse";

    private readonly ICategoryRepository _categories;
    private readonly ICategoryAdminReadQueries _reads;

    public DeleteCategoryCommandHandler(ICategoryRepository categories, ICategoryAdminReadQueries reads)
    {
        _categories = categories;
        _reads = reads;
    }

    public async Task<Result<CategoryAdminDto>> HandleAsync(string id, CancellationToken cancellationToken = default)
    {
        var category = await _reads.FindCategoryAsync(CategoryRules.NormalizeId(id), cancellationToken);
        if (category is null)
        {
            return Result<CategoryAdminDto>.Fail(AppError.Of(ErrorCodes.NotFound, "Category not found"));
        }

        var outcome = await _categories.TryDeleteAsync(category.Id, cancellationToken);
        switch (outcome)
        {
            case ReferenceDeleteOutcome.Deleted:
                return Result<CategoryAdminDto>.Ok(category);
            case ReferenceDeleteOutcome.NotFound:
                return Result<CategoryAdminDto>.Fail(AppError.Of(ErrorCodes.NotFound, "Category not found"));
            default:
                var count = (await _reads.FindCategoryAsync(category.Id, cancellationToken))?.ProductCount
                    ?? category.ProductCount;
                return Result<CategoryAdminDto>.Fail(AppError.Of(
                    InUseCode,
                    $"Category \"{category.Name.En}\" cannot be deleted: {count} product{(count == 1 ? " is" : "s are")} in it. "
                    + "Move those products to another category first."));
        }
    }
}
