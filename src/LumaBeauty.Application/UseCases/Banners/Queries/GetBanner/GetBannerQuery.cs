using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Banners.Common;

namespace LumaBeauty.Application.UseCases.Banners.Queries.GetBanner;

public sealed record GetBannerQuery(string Id) : IRequest<Result<BannerDto>>;

public sealed class GetBannerQueryHandler : IRequestHandler<GetBannerQuery, Result<BannerDto>>
{
    private readonly IProductReadQueries _reads;

    public GetBannerQueryHandler(IProductReadQueries reads)
    {
        _reads = reads;
    }

    public async Task<Result<BannerDto>> Handle(
        GetBannerQuery query,
        CancellationToken cancellationToken)
    {
        var id = query.Id;
        var banner = (await _reads.GetBannersAsync(activeOnly: false, cancellationToken))
            .FirstOrDefault(candidate => string.Equals(candidate.Id, id, StringComparison.Ordinal));

        return banner is null
            ? Result<BannerDto>.Fail(BannerErrors.NotFound())
            : Result<BannerDto>.Ok(banner);
    }
}
