using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Catalog;

namespace LumaBeauty.Application.Administration;

internal static class BrandRules
{
    public const int IdMaxLength = 64;
    public const int NameMaxLength = 200;
    public const int OriginMaxLength = 120;
    public const int LogoUrlMaxLength = 500;

    public static BrandDto ToDto(Brand brand) => new(brand.Id, brand.Name, brand.Origin, brand.LogoUrl);

    /// <summary>The tidied values to store, or the problems with the input (keyed by field, as the form names them).</summary>
    public static (string Name, string Origin, string? LogoUrl, Dictionary<string, string[]> Errors) Check(BrandWriteDto input)
    {
        var errors = new Dictionary<string, string[]>();

        var name = ReferenceDataRules.Tidy(input.Name);
        if (name.Length == 0)
        {
            errors["name"] = new[] { "Enter the brand name." };
        }
        else if (name.Length > NameMaxLength)
        {
            errors["name"] = new[] { $"A brand name is at most {NameMaxLength} characters." };
        }
        else if (string.Equals(name, ReferenceDataRules.ReservedId, StringComparison.OrdinalIgnoreCase))
        {
            errors["name"] = new[] { $"\"{name}\" is reserved by the storefront (it means every brand). Choose another name." };
        }

        var origin = ReferenceDataRules.Tidy(input.Origin);
        if (origin.Length > OriginMaxLength)
        {
            errors["origin"] = new[] { $"The origin is at most {OriginMaxLength} characters." };
        }

        var logo = (input.LogoUrl ?? string.Empty).Trim();
        if (logo.Length > LogoUrlMaxLength)
        {
            errors["logoUrl"] = new[] { $"The logo address is at most {LogoUrlMaxLength} characters." };
        }
        else if (logo.Length > 0 && !ReferenceDataRules.IsImageReference(logo))
        {
            errors["logoUrl"] = new[] { "Use an uploaded image or a full http(s) address." };
        }

        return (name, origin, logo.Length == 0 ? null : logo, errors);
    }

    public static AppError NameTaken(string name) => AppError.Validation(
        new Dictionary<string, string[]> { ["name"] = new[] { $"A brand named \"{name}\" already exists." } },
        $"A brand named \"{name}\" already exists.");
}

public sealed class GetBrandsAdminQueryHandler
{
    private readonly IBrandAdminReadQueries _reads;

    public GetBrandsAdminQueryHandler(IBrandAdminReadQueries reads) => _reads = reads;

    public Task<IReadOnlyList<BrandAdminDto>> HandleAsync(CancellationToken cancellationToken = default) =>
        _reads.GetBrandsAsync(cancellationToken);
}

public sealed class GetBrandAdminQueryHandler
{
    private readonly IBrandAdminReadQueries _reads;

    public GetBrandAdminQueryHandler(IBrandAdminReadQueries reads) => _reads = reads;

    public async Task<Result<BrandAdminDto>> HandleAsync(string id, CancellationToken cancellationToken = default)
    {
        var brand = await _reads.FindBrandAsync((id ?? string.Empty).Trim(), cancellationToken);
        return brand is null
            ? Result<BrandAdminDto>.Fail(AppError.Of(ErrorCodes.NotFound, "Brand not found"))
            : Result<BrandAdminDto>.Ok(brand);
    }
}

/// <summary>
/// Creates a brand. Its id is a slug of its name ("GlowLab Botanicals" becomes "glowlab-botanicals", the style of the
/// seeded brands), made once and never changed afterwards because the storefront links to it. When the slug is
/// taken the next free "-2", "-3", ... is used; the word "all" is never an id because the storefront reads it as
/// "every brand". Names are unique ignoring case and surrounding or repeated white space.
/// </summary>
public sealed class CreateBrandCommandHandler
{
    private const int MaxAttempts = 50;
    private const int SlugMaxLength = 48;

    private readonly IBrandRepository _brands;

    public CreateBrandCommandHandler(IBrandRepository brands) => _brands = brands;

    public async Task<Result<BrandDto>> HandleAsync(BrandWriteDto input, CancellationToken cancellationToken = default)
    {
        var (name, origin, logoUrl, errors) = BrandRules.Check(input);
        if (errors.Count > 0)
        {
            return Result<BrandDto>.Fail(AppError.Validation(errors, "Please correct the highlighted fields"));
        }

        if (await _brands.NameInUseAsync(name, null, cancellationToken))
        {
            return Result<BrandDto>.Fail(BrandRules.NameTaken(name));
        }

        var slug = ReferenceDataRules.Slugify(name, SlugMaxLength, "brand");
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            var number = slug == ReferenceDataRules.ReservedId ? attempt + 1 : attempt;
            var id = number == 1 ? slug : $"{slug}-{number}";
            if (await _brands.IdInUseAsync(id, cancellationToken))
            {
                continue;
            }

            var brand = new Brand { Id = id, Name = name, Origin = origin, LogoUrl = logoUrl };
            if (await _brands.TryAddAsync(brand, cancellationToken))
            {
                return Result<BrandDto>.Ok(BrandRules.ToDto(brand));
            }

            // Refused at the last moment: either another administrator just took the name, or the id. Tell them apart.
            if (await _brands.NameInUseAsync(name, null, cancellationToken))
            {
                return Result<BrandDto>.Fail(BrandRules.NameTaken(name));
            }
        }

        return Result<BrandDto>.Fail(AppError.Of(
            ErrorCodes.ValidationFailed, "Could not find a free identifier for this brand. Try a different name."));
    }
}

/// <summary>Changes a brand's name, origin and logo. Its id never changes, so products keep their brand.</summary>
public sealed class UpdateBrandCommandHandler
{
    private readonly IBrandRepository _brands;

    public UpdateBrandCommandHandler(IBrandRepository brands) => _brands = brands;

    public async Task<Result<BrandDto>> HandleAsync(
        string id, BrandWriteDto input, CancellationToken cancellationToken = default)
    {
        var brand = await _brands.GetForUpdateAsync((id ?? string.Empty).Trim(), cancellationToken);
        if (brand is null)
        {
            return Result<BrandDto>.Fail(AppError.Of(ErrorCodes.NotFound, "Brand not found"));
        }

        var (name, origin, logoUrl, errors) = BrandRules.Check(input);
        if (errors.Count > 0)
        {
            return Result<BrandDto>.Fail(AppError.Validation(errors, "Please correct the highlighted fields"));
        }

        if (await _brands.NameInUseAsync(name, brand.Id, cancellationToken))
        {
            return Result<BrandDto>.Fail(BrandRules.NameTaken(name));
        }

        brand.Name = name;
        brand.Origin = origin;
        brand.LogoUrl = logoUrl;

        return await _brands.TrySaveAsync(cancellationToken)
            ? Result<BrandDto>.Ok(BrandRules.ToDto(brand))
            : Result<BrandDto>.Fail(BrandRules.NameTaken(name));
    }
}

/// <summary>
/// Deletes a brand nobody uses. A brand with products (published or archived) is refused with the number of products
/// in the way: deleting it would orphan them, and the database would refuse it as well.
/// </summary>
public sealed class DeleteBrandCommandHandler
{
    public const string InUseCode = "BrandInUse";

    private readonly IBrandRepository _brands;
    private readonly IBrandAdminReadQueries _reads;

    public DeleteBrandCommandHandler(IBrandRepository brands, IBrandAdminReadQueries reads)
    {
        _brands = brands;
        _reads = reads;
    }

    public async Task<Result<BrandDto>> HandleAsync(string id, CancellationToken cancellationToken = default)
    {
        var brand = await _reads.FindBrandAsync((id ?? string.Empty).Trim(), cancellationToken);
        if (brand is null)
        {
            return Result<BrandDto>.Fail(AppError.Of(ErrorCodes.NotFound, "Brand not found"));
        }

        var outcome = await _brands.TryDeleteAsync(brand.Id, cancellationToken);
        switch (outcome)
        {
            case ReferenceDeleteOutcome.Deleted:
                return Result<BrandDto>.Ok(new BrandDto(brand.Id, brand.Name, brand.Origin, brand.LogoUrl));
            case ReferenceDeleteOutcome.NotFound:
                return Result<BrandDto>.Fail(AppError.Of(ErrorCodes.NotFound, "Brand not found"));
            default:
                var count = (await _reads.FindBrandAsync(brand.Id, cancellationToken))?.ProductCount ?? brand.ProductCount;
                return Result<BrandDto>.Fail(AppError.Of(
                    InUseCode,
                    $"Brand \"{brand.Name}\" cannot be deleted: {count} product{(count == 1 ? " uses" : "s use")} it. "
                    + "Move those products to another brand first."));
        }
    }
}
