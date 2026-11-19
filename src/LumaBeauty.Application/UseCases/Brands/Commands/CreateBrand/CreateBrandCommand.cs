using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Brands.Common;
using LumaBeauty.Domain.Catalog;

namespace LumaBeauty.Application.UseCases.Brands.Commands.CreateBrand;

public sealed record CreateBrandCommand(BrandWriteDto Input) : IRequest<Result<BrandDto>>;

/// <summary>
/// Creates a brand. Its key is minted here and means nothing; its slug is made from its name ("GlowLab Botanicals"
/// becomes "glowlab-botanicals", the style of the seeded brands) and never changes afterwards because the storefront
/// links to it. When the slug is taken the next free "-2", "-3", ... is used; the word "all" is never a slug because
/// the storefront reads it as "every brand". Names are unique ignoring case and surrounding or repeated white space.
/// </summary>
public sealed class CreateBrandCommandHandler : IRequestHandler<CreateBrandCommand, Result<BrandDto>>
{
    private const int MaxAttempts = 50;

    private readonly IBrandRepository _brands;

    public CreateBrandCommandHandler(IBrandRepository brands)
    {
        _brands = brands;
    }

    public async Task<Result<BrandDto>> Handle(
        CreateBrandCommand command,
        CancellationToken cancellationToken)
    {
        var input = command.Input;
        var (name, origin, logoUrl) = BrandRules.Normalize(input);

        if (await _brands.NameInUseAsync(name, null, cancellationToken))
        {
            return Result<BrandDto>.Fail(BrandRules.NameTaken(name));
        }

        var candidate = ReferenceDataRules.Slugify(name, BrandRules.SlugMaxLength, "brand");
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            var number = candidate == ReferenceDataRules.ReservedId ? attempt + 1 : attempt;
            var slug = number == 1 ? candidate : $"{candidate}-{number}";
            if (await _brands.SlugInUseAsync(slug, cancellationToken))
            {
                continue;
            }

            var brand = new Brand
            {
                Id = $"brand-{Guid.NewGuid():N}",
                Slug = slug,
                Name = name,
                Origin = origin,
                LogoUrl = logoUrl
            };

            if (await _brands.TryAddAsync(brand, cancellationToken))
            {
                return Result<BrandDto>.Ok(BrandRules.ToDto(brand));
            }

            // Refused at the last moment: either another administrator just took the name, or the slug. Tell them apart.
            if (await _brands.NameInUseAsync(name, null, cancellationToken))
            {
                return Result<BrandDto>.Fail(BrandRules.NameTaken(name));
            }
        }

        return Result<BrandDto>.Fail(AppError.Of(
            ErrorCodes.ValidationFailed, "Could not find a free identifier for this brand. Try a different name."));
    }
}
