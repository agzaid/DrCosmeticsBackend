using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Customers.Queries.ListCodWatchAlerts;

public sealed record ListCodWatchAlertsQuery(bool UnreadOnly, int Limit = 20) : IRequest<CodWatchAlertsDto>;

public sealed class ListCodWatchAlertsQueryHandler
    : IRequestHandler<ListCodWatchAlertsQuery, CodWatchAlertsDto>
{
    private readonly ICodWatchlistQueries _reads;

    public ListCodWatchAlertsQueryHandler(ICodWatchlistQueries reads) => _reads = reads;

    public Task<CodWatchAlertsDto> Handle(
        ListCodWatchAlertsQuery query, CancellationToken cancellationToken) =>
        _reads.ListAlertsAsync(query.UnreadOnly, Math.Clamp(query.Limit, 1, 100), cancellationToken);
}
