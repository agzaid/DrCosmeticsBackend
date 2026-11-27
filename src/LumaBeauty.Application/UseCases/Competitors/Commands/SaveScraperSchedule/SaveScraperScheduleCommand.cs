using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Competitors.Commands.SaveScraperSchedule;

/// <param name="Enabled">Whether the server reads every linked page by itself each day.</param>
/// <param name="Time">The time of the shop's day it starts, 24-hour <c>HH:mm</c>.</param>
public sealed record SaveScraperScheduleCommand(bool? Enabled, string? Time, string ActorId)
    : IRequest<Result<ScraperScheduleDto>>;

/// <summary>
/// Switches the automatic price check on or off and sets the time of day it starts. The schedule only ever reads pages:
/// a price changes when an administrator applies it, never by itself. Saving starts the schedule afresh, so the first
/// run is the next time the clock reads the chosen time, not one that has just passed.
/// </summary>
public sealed class SaveScraperScheduleCommandHandler
    : IRequestHandler<SaveScraperScheduleCommand, Result<ScraperScheduleDto>>
{
    private readonly IScraperScheduleStore _schedule;
    private readonly IClock _clock;

    public SaveScraperScheduleCommandHandler(IScraperScheduleStore schedule, IClock clock)
    {
        _schedule = schedule;
        _clock = clock;
    }

    public async Task<Result<ScraperScheduleDto>> Handle(
        SaveScraperScheduleCommand command,
        CancellationToken cancellationToken)
    {
        var problems = new Dictionary<string, string[]>();
        if (command.Enabled is null)
        {
            problems["enabled"] = new[] { "Say whether the automatic price check is on or off." };
        }

        if (!ScraperScheduleRules.TryParseTime(command.Time, out var minutes))
        {
            problems["time"] = new[] { "Enter the time as hours and minutes on a 24-hour clock, for example 03:00." };
        }

        if (problems.Count > 0)
        {
            return Result<ScraperScheduleDto>.Fail(AppError.Validation(problems));
        }

        var now = _clock.UtcNow;
        var actor = string.IsNullOrWhiteSpace(command.ActorId) ? "admin" : command.ActorId.Trim();
        var saved = await _schedule.SaveAsync(command.Enabled!.Value, minutes, actor, now, cancellationToken);

        return ScraperScheduleRules.Describe(saved, now, StoreTimeZone.Zone);
    }
}
