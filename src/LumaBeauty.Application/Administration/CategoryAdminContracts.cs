using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Catalog;

namespace LumaBeauty.Application.Administration;

/// <summary>
/// A category as an administrator edits it. <paramref name="Id"/> (the slug) is used when creating and ignored when
/// updating: it is the category's identity and products refer to it.
/// </summary>
public sealed record CategoryWriteDto(
    string? Id,
    LocalizedDto? Name,
    LocalizedDto? Description,
    string? IconName,
    string? ImageUrl);

/// <summary>A category for the administration pages, with how many products (published or archived) are in it.</summary>
public sealed record CategoryAdminDto(
    string Id,
    LocalizedDto Name,
    LocalizedDto Description,
    string IconName,
    string ImageUrl,
    int ProductCount);

public interface ICategoryRepository
{
    Task<Category?> GetForUpdateAsync(string id, CancellationToken cancellationToken = default);

    Task<bool> IdInUseAsync(string id, CancellationToken cancellationToken = default);

    /// <summary>The display position after the last category: the storefront lists categories in this order.</summary>
    Task<int> NextSortOrderAsync(CancellationToken cancellationToken = default);

    /// <summary>Saves a new category. False when the database refused it because the id was taken a moment ago.</summary>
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
