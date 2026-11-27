using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Competitors.Queries.GetScraperSchedule;

public sealed record GetScraperScheduleQuery : IRequest<ScraperScheduleDto>;

/// <summary>The automatic price check as it stands: whether it is on, when it runs next and how its latest run went.</summary>
public sealed class GetScraperScheduleQueryHandler : IRequestHandler<GetScraperScheduleQuery, ScraperScheduleDto>
{
    private readonly IScraperScheduleStore _schedule;
    private readonly IClock _clock;

    public GetScraperScheduleQueryHandler(IScraperScheduleStore schedule, IClock clock)
    {
        _schedule = schedule;
        _clock = clock;
    }

    public async Task<ScraperScheduleDto> Handle(GetScraperScheduleQuery query, CancellationToken cancellationToken) =>
        ScraperScheduleRules.Describe(await _schedule.GetAsync(cancellationToken), _clock.UtcNow, StoreTimeZone.Zone);
}
