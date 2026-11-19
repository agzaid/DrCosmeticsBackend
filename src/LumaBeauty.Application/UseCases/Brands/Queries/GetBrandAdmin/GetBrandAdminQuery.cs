using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Brands.Queries.GetBrandAdmin;

public sealed record GetBrandAdminQuery(string Id) : IRequest<Result<BrandAdminDto>>;

public sealed class GetBrandAdminQueryHandler : IRequestHandler<GetBrandAdminQuery, Result<BrandAdminDto>>
{
    private readonly IBrandAdminReadQueries _reads;

    public GetBrandAdminQueryHandler(IBrandAdminReadQueries reads)
    {
        _reads = reads;
    }

    public async Task<Result<BrandAdminDto>> Handle(
        GetBrandAdminQuery query,
        CancellationToken cancellationToken)
    {
        var id = query.Id;
        var brand = await _reads.FindBrandAsync((id ?? string.Empty).Trim(), cancellationToken);
        return brand is null
            ? Result<BrandAdminDto>.Fail(AppError.Of(ErrorCodes.NotFound, "Brand not found"))
            : Result<BrandAdminDto>.Ok(brand);
    }
}
