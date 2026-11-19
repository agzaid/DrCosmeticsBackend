using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Banners.Queries.GetBanners;

/// <param name="ActiveOnly">The storefront asks for the live banners; the administration pages ask for all of them.</param>
public sealed record GetBannersQuery(bool ActiveOnly) : IRequest<IReadOnlyList<BannerDto>>;

public sealed class GetBannersQueryHandler : IRequestHandler<GetBannersQuery, IReadOnlyList<BannerDto>>
{
    private readonly IProductReadQueries _queries;

    public GetBannersQueryHandler(IProductReadQueries queries)
    {
        _queries = queries;
    }

    public Task<IReadOnlyList<BannerDto>> Handle(
        GetBannersQuery query,
        CancellationToken cancellationToken)
        => _queries.GetBannersAsync(query.ActiveOnly, cancellationToken);
}
