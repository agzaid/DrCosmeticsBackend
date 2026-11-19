using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Brands.Queries.GetBrands;

public sealed record GetBrandsQuery : IRequest<IReadOnlyList<BrandDto>>;

public sealed class GetBrandsQueryHandler : IRequestHandler<GetBrandsQuery, IReadOnlyList<BrandDto>>
{
    private readonly IProductReadQueries _queries;

    public GetBrandsQueryHandler(IProductReadQueries queries)
    {
        _queries = queries;
    }

    public Task<IReadOnlyList<BrandDto>> Handle(
        GetBrandsQuery query,
        CancellationToken cancellationToken)
        => _queries.GetBrandsAsync(cancellationToken);
}
