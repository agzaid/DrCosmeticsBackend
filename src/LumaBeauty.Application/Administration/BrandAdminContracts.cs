using LumaBeauty.Domain.Catalog;

namespace LumaBeauty.Application.Administration;

/// <summary>A brand as an administrator edits it. The id is never part of it: it is made once, from the name.</summary>
public sealed record BrandWriteDto(string? Name, string? Origin, string? LogoUrl);

/// <summary>A brand for the administration pages, with how many products (published or archived) carry it.</summary>
public sealed record BrandAdminDto(string Id, string Name, string Origin, string? LogoUrl, int ProductCount);

public interface IBrandRepository
{
    Task<Brand?> GetForUpdateAsync(string id, CancellationToken cancellationToken = default);

    /// <summary>Whether another brand already has this name (case-insensitive). <paramref name="exceptId"/> is the brand being edited.</summary>
    Task<bool> NameInUseAsync(string name, string? exceptId, CancellationToken cancellationToken = default);

    Task<bool> IdInUseAsync(string id, CancellationToken cancellationToken = default);

    /// <summary>Saves a new brand. False when the database refused it because the name or the id was taken a moment ago.</summary>
    Task<bool> TryAddAsync(Brand brand, CancellationToken cancellationToken = default);

    /// <summary>Saves the changes made to a brand loaded with <see cref="GetForUpdateAsync"/>. False when its new name is taken.</summary>
    Task<bool> TrySaveAsync(CancellationToken cancellationToken = default);

    /// <summary>One guarded statement: deletes the brand only if no product uses it, so a product added meanwhile is never orphaned.</summary>
    Task<ReferenceDeleteOutcome> TryDeleteAsync(string id, CancellationToken cancellationToken = default);
}

public interface IBrandAdminReadQueries
{
    /// <summary>Every brand by name, with its product count.</summary>
    Task<IReadOnlyList<BrandAdminDto>> GetBrandsAsync(CancellationToken cancellationToken = default);

    Task<BrandAdminDto?> FindBrandAsync(string id, CancellationToken cancellationToken = default);
}
