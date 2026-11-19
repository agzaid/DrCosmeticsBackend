using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Brands.Common;

namespace LumaBeauty.Application.UseCases.Brands.Commands.UpdateBrand;

public sealed record UpdateBrandCommand(string Id, BrandWriteDto Input) : IRequest<Result<BrandDto>>;

/// <summary>Changes a brand's name, origin and logo. Its id never changes, so products keep their brand.</summary>
public sealed class UpdateBrandCommandHandler : IRequestHandler<UpdateBrandCommand, Result<BrandDto>>
{
    private readonly IBrandRepository _brands;

    public UpdateBrandCommandHandler(IBrandRepository brands)
    {
        _brands = brands;
    }

    public async Task<Result<BrandDto>> Handle(
        UpdateBrandCommand command,
        CancellationToken cancellationToken)
    {
        var id = command.Id;
        var input = command.Input;
        var brand = await _brands.GetForUpdateAsync((id ?? string.Empty).Trim(), cancellationToken);
        if (brand is null)
        {
            return Result<BrandDto>.Fail(AppError.Of(ErrorCodes.NotFound, "Brand not found"));
        }

        var (name, origin, logoUrl) = BrandRules.Normalize(input);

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
