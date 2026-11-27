using LumaBeauty.Application.Administration;
using LumaBeauty.Domain.Competitors;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.Repositories;

public sealed class ScraperScheduleStore : IScraperScheduleStore
{
    private readonly ApplicationDbContext _db;

    public ScraperScheduleStore(ApplicationDbContext db) => _db = db;

    public async Task<ScraperScheduleState> GetAsync(CancellationToken cancellationToken = default)
    {
        var row = await _db.ScraperSchedules
            .AsNoTracking()
            .FirstOrDefaultAsync(schedule => schedule.Id == ScraperSchedule.SingletonId, cancellationToken);

        return row is null
            ? new ScraperScheduleState(false, ScraperScheduleRules.DefaultTimeOfDayMinutes, null, null)
            : Map(row);
    }

    public async Task<ScraperScheduleState> SaveAsync(
        bool enabled,
        int timeOfDayMinutes,
        string updatedBy,
        DateTime nowUtc,
        CancellationToken cancellationToken = default)
    {
        var row = await _db.ScraperSchedules
            .FirstOrDefaultAsync(schedule => schedule.Id == ScraperSchedule.SingletonId, cancellationToken);

        if (row is null)
        {
            row = new ScraperSchedule();
            _db.ScraperSchedules.Add(row);
        }

        // Only these columns are written: the record of the latest run belongs to the run, which may be going right now.
        row.Enabled = enabled;
        row.TimeOfDayMinutes = timeOfDayMinutes;
        row.UpdatedAtUtc = nowUtc;
        row.UpdatedBy = updatedBy;

        await _db.SaveChangesAsync(cancellationToken);
        return Map(row);
    }

    public async Task<bool> TryStartRunAsync(DateTime dueUtc, DateTime nowUtc, CancellationToken cancellationToken = default) =>
        await _db.ScraperSchedules
            .Where(schedule => schedule.Id == ScraperSchedule.SingletonId
                && schedule.Enabled
                && (schedule.LastRunStartedAtUtc == null || schedule.LastRunStartedAtUtc < dueUtc))
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(schedule => schedule.LastRunStartedAtUtc, nowUtc)
                    .SetProperty(schedule => schedule.LastRunFinishedAtUtc, (DateTime?)null)
                    .SetProperty(schedule => schedule.LastRunTotal, 0)
                    .SetProperty(schedule => schedule.LastRunDone, 0)
                    .SetProperty(schedule => schedule.LastRunFound, 0)
                    .SetProperty(schedule => schedule.LastRunInterrupted, false),
                cancellationToken) == 1;

    public async Task<bool> TryReportRunAsync(int total, int done, int found, CancellationToken cancellationToken = default) =>
        await Running()
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(schedule => schedule.LastRunTotal, total)
                    .SetProperty(schedule => schedule.LastRunDone, done)
                    .SetProperty(schedule => schedule.LastRunFound, found),
                cancellationToken) == 1;

    public async Task<bool> TryFinishRunAsync(DateTime nowUtc, bool interrupted, CancellationToken cancellationToken = default) =>
        await Running()
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(schedule => schedule.LastRunFinishedAtUtc, nowUtc)
                    .SetProperty(schedule => schedule.LastRunInterrupted, interrupted),
                cancellationToken) == 1;

    public Task<bool> TryAbandonUnfinishedRunAsync(DateTime nowUtc, CancellationToken cancellationToken = default) =>
        TryFinishRunAsync(nowUtc, interrupted: true, cancellationToken);

    /// <summary>The row, when a run has started and not ended.</summary>
    private IQueryable<ScraperSchedule> Running() =>
        _db.ScraperSchedules.Where(schedule => schedule.Id == ScraperSchedule.SingletonId
            && schedule.LastRunStartedAtUtc != null
            && schedule.LastRunFinishedAtUtc == null);

    private static ScraperScheduleState Map(ScraperSchedule row) => new(
        row.Enabled,
        row.TimeOfDayMinutes,
        AsUtc(row.UpdatedAtUtc),
        row.LastRunStartedAtUtc is { } started
            ? new ScraperRunDto(
                AsUtc(started),
                row.LastRunFinishedAtUtc is { } finished ? AsUtc(finished) : null,
                row.LastRunTotal,
                row.LastRunDone,
                row.LastRunFound,
                row.LastRunInterrupted)
            : null);

    private static DateTime AsUtc(DateTime value) =>
        value.Kind == DateTimeKind.Utc ? value : DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
