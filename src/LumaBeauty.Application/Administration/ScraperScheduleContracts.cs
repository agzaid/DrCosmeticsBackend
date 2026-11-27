using System.Globalization;

namespace LumaBeauty.Application.Administration;

// ---------------------------------------------------------------------------------------------------------------------
// What the pages show
// ---------------------------------------------------------------------------------------------------------------------

/// <summary>How the latest automatic run of the price scraper went (or is going).</summary>
/// <param name="FinishedAtUtc">Null while the run is going.</param>
/// <param name="Total">How many linked pages the run set out to read.</param>
/// <param name="Done">How many it has read so far, with or without finding a price.</param>
/// <param name="Found">How many of those pages showed a price.</param>
/// <param name="Interrupted">The run ended before it had read every page (the host stopped, or something failed).</param>
public sealed record ScraperRunDto(
    DateTime StartedAtUtc,
    DateTime? FinishedAtUtc,
    int Total,
    int Done,
    int Found,
    bool Interrupted);

/// <summary>The schedule as it is stored.</summary>
/// <param name="TimeOfDayMinutes">Minutes after midnight on the shop's clock.</param>
/// <param name="UpdatedAtUtc">When an administrator last saved it; null while nobody ever did (the defaults apply).</param>
public sealed record ScraperScheduleState(
    bool Enabled,
    int TimeOfDayMinutes,
    DateTime? UpdatedAtUtc,
    ScraperRunDto? LastRun);

/// <summary>The schedule as the administration client shows it.</summary>
/// <param name="Time">24-hour <c>HH:mm</c> on the shop's clock.</param>
/// <param name="TimeZone">The time zone that clock is in (an IANA name when the host knows one).</param>
/// <param name="NextRunAtUtc">When the next automatic run starts; null while the schedule is off.</param>
public sealed record ScraperScheduleDto(
    bool Enabled,
    string Time,
    string TimeZone,
    DateTime? NextRunAtUtc,
    ScraperRunDto? LastRun);

// ---------------------------------------------------------------------------------------------------------------------
// Rules
// ---------------------------------------------------------------------------------------------------------------------

/// <summary>
/// When the automatic price check runs. A run happens once a day at a time of the shop's day, never for a moment that
/// came before the schedule was saved (so what the page says is "next" is what happens), and never twice for one moment.
/// </summary>
public static class ScraperScheduleRules
{
    /// <summary>Where a schedule that was never saved starts: the shop is asleep and its customers are not waiting.</summary>
    public const int DefaultTimeOfDayMinutes = 3 * 60;

    /// <summary>
    /// A run whose moment has passed still starts when no more than this has gone by (the host was restarting at the
    /// time). Later than that the moment is let go and the run waits for the next day: a check at an hour nobody chose
    /// is worse than one missed check.
    /// </summary>
    public static readonly TimeSpan CatchUp = TimeSpan.FromHours(1);

    /// <summary>Reads <c>HH:mm</c> on a 24-hour clock, two digits each; anything else is not a time of day.</summary>
    public static bool TryParseTime(string? text, out int minutes)
    {
        minutes = 0;
        if (text is not { Length: 5 } || text[2] != ':'
            || !int.TryParse(text.AsSpan(0, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var hours)
            || !int.TryParse(text.AsSpan(3, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var mins)
            || hours > 23
            || mins > 59)
        {
            return false;
        }

        minutes = hours * 60 + mins;
        return true;
    }

    public static string FormatTime(int minutes) =>
        string.Create(CultureInfo.InvariantCulture, $"{minutes / 60:00}:{minutes % 60:00}");

    /// <summary>The first moment the schedule fires after <paramref name="nowUtc"/>.</summary>
    public static DateTime NextRunUtc(int timeOfDayMinutes, DateTime nowUtc, TimeZoneInfo zone)
    {
        var today = ShopDay(nowUtc, zone);
        var candidate = OccurrenceUtc(today, timeOfDayMinutes, zone);
        return candidate > nowUtc ? candidate : OccurrenceUtc(today.AddDays(1), timeOfDayMinutes, zone);
    }

    /// <summary>The last moment the schedule fired at or before <paramref name="nowUtc"/>.</summary>
    public static DateTime LatestRunUtc(int timeOfDayMinutes, DateTime nowUtc, TimeZoneInfo zone)
    {
        var today = ShopDay(nowUtc, zone);
        var candidate = OccurrenceUtc(today, timeOfDayMinutes, zone);
        return candidate <= nowUtc ? candidate : OccurrenceUtc(today.AddDays(-1), timeOfDayMinutes, zone);
    }

    /// <summary>
    /// The scheduled moment a run is due for right now; null when none is. A run is due when the schedule is on, its
    /// latest moment came after it was last saved and is not older than <see cref="CatchUp"/>, and no run has started
    /// for that moment yet.
    /// </summary>
    public static DateTime? DueRunUtc(ScraperScheduleState state, DateTime nowUtc, TimeZoneInfo zone)
    {
        if (!state.Enabled)
        {
            return null;
        }

        var due = LatestRunUtc(state.TimeOfDayMinutes, nowUtc, zone);
        if (state.UpdatedAtUtc is { } savedAt && due <= savedAt)
        {
            return null;
        }

        if (nowUtc - due > CatchUp)
        {
            return null;
        }

        return state.LastRun is { } last && last.StartedAtUtc >= due ? null : due;
    }

    public static ScraperScheduleDto Describe(ScraperScheduleState state, DateTime nowUtc, TimeZoneInfo zone) =>
        new(
            state.Enabled,
            FormatTime(state.TimeOfDayMinutes),
            ZoneName(zone),
            state.Enabled ? NextRunUtc(state.TimeOfDayMinutes, nowUtc, zone) : null,
            state.LastRun);

    /// <summary>The zone's IANA name when the host can tell it (a browser knows that one), else the host's own id.</summary>
    public static string ZoneName(TimeZoneInfo zone)
    {
        if (zone.HasIanaId)
        {
            return zone.Id;
        }

        return TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? iana : zone.Id;
    }

    private static DateOnly ShopDay(DateTime nowUtc, TimeZoneInfo zone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), zone));

    /// <summary>
    /// The moment a shop day's time of day happens. When the clocks jump forward over it, it does not exist that day and
    /// happens when the standard-time clock reads it; when the clocks go back and it happens twice, it is the later one.
    /// Either way a day has exactly one.
    /// </summary>
    private static DateTime OccurrenceUtc(DateOnly shopDay, int timeOfDayMinutes, TimeZoneInfo zone)
    {
        var local = shopDay.ToDateTime(new TimeOnly(timeOfDayMinutes / 60, timeOfDayMinutes % 60), DateTimeKind.Unspecified);

        return zone.IsInvalidTime(local)
            ? DateTime.SpecifyKind(local - zone.GetUtcOffset(local), DateTimeKind.Utc)
            : TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }
}

// ---------------------------------------------------------------------------------------------------------------------
// Port
// ---------------------------------------------------------------------------------------------------------------------

/// <summary>
/// Where the schedule and the record of its latest run are kept (one row). Each <c>Try…</c> write belongs to the runner
/// and is a single guarded statement that saves itself.
/// </summary>
public interface IScraperScheduleStore
{
    /// <summary>The stored schedule; the defaults (off, 03:00) when nobody ever saved one.</summary>
    Task<ScraperScheduleState> GetAsync(CancellationToken cancellationToken = default);

    /// <summary>Writes the schedule, leaves the record of the latest run alone, and answers with what is stored.</summary>
    Task<ScraperScheduleState> SaveAsync(
        bool enabled,
        int timeOfDayMinutes,
        string updatedBy,
        DateTime nowUtc,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Takes the run of the scheduled moment <paramref name="dueUtc"/> and marks it started, with nothing read yet.
    /// False when the schedule is off or a run has already started for that moment (here or on another host).
    /// </summary>
    Task<bool> TryStartRunAsync(DateTime dueUtc, DateTime nowUtc, CancellationToken cancellationToken = default);

    /// <summary>Records how far the run going now has got. False when no run is going.</summary>
    Task<bool> TryReportRunAsync(int total, int done, int found, CancellationToken cancellationToken = default);

    /// <summary>Marks the run going now as ended. False when no run is going.</summary>
    Task<bool> TryFinishRunAsync(DateTime nowUtc, bool interrupted, CancellationToken cancellationToken = default);

    /// <summary>
    /// A run that was going when the host stopped never reports its end; this closes it as interrupted. Only for the
    /// start of a host, when nothing of this one can be running.
    /// </summary>
    Task<bool> TryAbandonUnfinishedRunAsync(DateTime nowUtc, CancellationToken cancellationToken = default);
}
