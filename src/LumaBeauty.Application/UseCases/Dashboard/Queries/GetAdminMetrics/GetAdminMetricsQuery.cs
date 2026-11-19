using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Dashboard.Queries.GetAdminMetrics;

public sealed record GetAdminMetricsQuery : IRequest<AdminMetricsDto>;

public sealed class GetAdminMetricsQueryHandler
    : IRequestHandler<GetAdminMetricsQuery, AdminMetricsDto>
{
    private readonly IAdminMetricsQueries _queries;

    public GetAdminMetricsQueryHandler(IAdminMetricsQueries queries)
    {
        _queries = queries;
    }

    public Task<AdminMetricsDto> Handle(
        GetAdminMetricsQuery query,
        CancellationToken cancellationToken)
        => _queries.GetAsync(cancellationToken);
}
