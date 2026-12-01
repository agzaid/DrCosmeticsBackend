using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Catalog;

namespace LumaBeauty.Application.Administration;

/// <summary>
/// A category as an administrator edits it. <paramref name="Slug"/> is chosen when creating and ignored when
/// updating: storefront links carry it, so it never changes. The category's key is made for it and never typed.
/// </summary>
public sealed record CategoryWriteDto(
    string? Slug,
    LocalizedDto? Name,
    LocalizedDto? Description,
    string? IconName,
    string? ImageUrl,
    bool Active);

/// <summary>A category for the administration pages, with how many products (published or archived) are in it.</summary>
public sealed record CategoryAdminDto(
    string Id,
    string Slug,
    LocalizedDto Name,
    LocalizedDto Description,
    string IconName,
    string ImageUrl,
    int ProductCount,
    bool Active);

public interface ICategoryRepository
{
    Task<Category?> GetForUpdateAsync(string id, CancellationToken cancellationToken = default);

    /// <summary>Whether a category already has this slug. Storefront links carry it, so it is unique.</summary>
    Task<bool> SlugInUseAsync(string slug, CancellationToken cancellationToken = default);

    /// <summary>The display position after the last category: the storefront lists categories in this order.</summary>
    Task<int> NextSortOrderAsync(CancellationToken cancellationToken = default);

    /// <summary>Saves a new category. False when the database refused it because the slug was taken a moment ago.</summary>
    Task<bool> TryAddAsync(Category category, CancellationToken cancellationToken = default);

    /// <summary>One guarded statement: deletes the category only if no product is in it.</summary>
    Task<ReferenceDeleteOutcome> TryDeleteAsync(string id, CancellationToken cancellationToken = default);
}

public interface ICategoryAdminReadQueries
{
    /// <summary>Every category in storefront order, with its product count.</summary>
    Task<IReadOnlyList<CategoryAdminDto>> GetCategoriesAsync(CancellationToken cancellationToken = default);

    Task<CategoryAdminDto?> FindCategoryAsync(string id, CancellationToken cancellationToken = default);
}
