using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Brands.Commands.DeleteBrand;

public sealed record DeleteBrandCommand(string Id) : IRequest<Result<BrandDto>>;

/// <summary>
/// Deletes a brand nobody uses. A brand with products (published or archived) is refused with the number of products
/// in the way: deleting it would orphan them, and the database would refuse it as well.
/// </summary>
public sealed class DeleteBrandCommandHandler : IRequestHandler<DeleteBrandCommand, Result<BrandDto>>
{
    public const string InUseCode = "BrandInUse";

    private readonly IBrandRepository _brands;
    private readonly IBrandAdminReadQueries _reads;

    public DeleteBrandCommandHandler(IBrandRepository brands, IBrandAdminReadQueries reads)
    {
        _brands = brands;
        _reads = reads;
    }

    public async Task<Result<BrandDto>> Handle(
        DeleteBrandCommand command,
        CancellationToken cancellationToken)
    {
        var id = command.Id;
        var brand = await _reads.FindBrandAsync((id ?? string.Empty).Trim(), cancellationToken);
        if (brand is null)
        {
            return Result<BrandDto>.Fail(AppError.Of(ErrorCodes.NotFound, "Brand not found"));
        }

        var outcome = await _brands.TryDeleteAsync(brand.Id, cancellationToken);
        switch (outcome)
        {
            case ReferenceDeleteOutcome.Deleted:
                return Result<BrandDto>.Ok(new BrandDto(brand.Id, brand.Slug, brand.Name, brand.Origin, brand.LogoUrl));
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
