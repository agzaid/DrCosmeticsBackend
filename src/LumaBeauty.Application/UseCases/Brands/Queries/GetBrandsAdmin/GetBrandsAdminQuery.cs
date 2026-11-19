using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Brands.Queries.GetBrandsAdmin;

public sealed record GetBrandsAdminQuery : IRequest<IReadOnlyList<BrandAdminDto>>;

public sealed class GetBrandsAdminQueryHandler : IRequestHandler<GetBrandsAdminQuery, IReadOnlyList<BrandAdminDto>>
{
    private readonly IBrandAdminReadQueries _reads;

    public GetBrandsAdminQueryHandler(IBrandAdminReadQueries reads)
    {
        _reads = reads;
    }

    public Task<IReadOnlyList<BrandAdminDto>> Handle(
        GetBrandsAdminQuery query,
        CancellationToken cancellationToken)
        => _reads.GetBrandsAsync(cancellationToken);
}
