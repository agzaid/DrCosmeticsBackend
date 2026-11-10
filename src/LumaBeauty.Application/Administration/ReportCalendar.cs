using System.Globalization;
using LumaBeauty.Application.Common;

namespace LumaBeauty.Application.Administration;

/// <summary>
/// The shop's calendar over UTC timestamps. Orders are stored in UTC but a report's "day" is the shop's day, and the
/// shop's UTC offset changes with daylight saving: some local days are 23 or 25 hours long, and on the day the clocks
/// go forward at midnight there is no local midnight at all. This class answers the three questions a report needs
/// without ever throwing for those days.
/// </summary>
public sealed class StoreCalendar
{
    private static readonly TimeSpan ProbeStep = TimeSpan.FromHours(6);

    private readonly TimeZoneInfo _zone;

    public StoreCalendar(TimeZoneInfo zone) => _zone = zone;

    /// <summary>The shop's calendar date of a UTC moment.</summary>
    public DateOnly DateOf(DateTime utc) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), _zone));

    /// <summary>
    /// The first moment, in UTC, of a shop day. When the clocks jump forward over local midnight that moment is the
    /// jump itself; when midnight happens twice it is the first of the two.
    /// </summary>
    public DateTime StartOfDayUtc(DateOnly date)
    {
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);

        if (_zone.IsInvalidTime(local))
        {
            // For a time that does not exist, GetUtcOffset answers with the offset in force before the jump.
            return DateTime.SpecifyKind(local - _zone.GetUtcOffset(local), DateTimeKind.Utc);
        }

        if (_zone.IsAmbiguousTime(local))
        {
            return DateTime.SpecifyKind(local - _zone.GetAmbiguousTimeOffsets(local).Max(), DateTimeKind.Utc);
        }

        return TimeZoneInfo.ConvertTimeToUtc(local, _zone);
    }

    /// <summary>
    /// Splits [<paramref name="startUtc"/>, <paramref name="endUtcExclusive"/>) at every change of the shop's UTC
    /// offset, so inside a segment "shop day = date of (UTC + offset)" holds exactly.
    /// </summary>
    public IReadOnlyList<UtcOffsetSegment> Segments(DateTime startUtc, DateTime endUtcExclusive)
    {
        var segments = new List<UtcOffsetSegment>();
        var segmentStart = startUtc;
        var offset = OffsetMinutesAt(startUtc);
        var previousProbe = startUtc;

        foreach (var probe in Probes(startUtc, endUtcExclusive))
        {
            var probeOffset = OffsetMinutesAt(probe);
            if (probeOffset == offset)
            {
                previousProbe = probe;
                continue;
            }

            // The offset changed somewhere in (previousProbe, probe]: find the first moment that has the new one.
            var low = previousProbe;
            var high = probe;
            while (high - low > TimeSpan.FromTicks(1))
            {
                var middle = low + TimeSpan.FromTicks((high - low).Ticks / 2);
                if (OffsetMinutesAt(middle) == offset)
                {
                    low = middle;
                }
                else
                {
                    high = middle;
                }
            }

            segments.Add(new UtcOffsetSegment(segmentStart, high, offset));
            segmentStart = high;
            offset = probeOffset;
            previousProbe = probe;
        }

        if (segmentStart < endUtcExclusive)
        {
            segments.Add(new UtcOffsetSegment(segmentStart, endUtcExclusive, offset));
        }

        return segments;
    }

    private int OffsetMinutesAt(DateTime utc) =>
        (int)_zone.GetUtcOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).TotalMinutes;

    private static IEnumerable<DateTime> Probes(DateTime startUtc, DateTime endUtcExclusive)
    {
        for (var probe = startUtc + ProbeStep; probe < endUtcExclusive; probe += ProbeStep)
        {
            yield return probe;
        }

        yield return endUtcExclusive - TimeSpan.FromTicks(1);
    }
}

/// <summary>A validated report range with its UTC bounds.</summary>
public sealed record ReportWindow(
    DateOnly From, DateOnly To, DateTime StartUtc, DateTime EndUtcExclusive, StoreCalendar Calendar)
{
    public ReportRangeDto Range => new(From, To);
}

internal static class ReportRanges
{
    private static readonly DateOnly Earliest = new(2000, 1, 1);
    private static readonly DateOnly Latest = new(2100, 12, 31);

    public static Result<ReportWindow> Resolve(ReportPeriodInput input, DateTime nowUtc)
    {
        var calendar = new StoreCalendar(input.StoreTimeZone);

        DateOnly from;
        DateOnly to;
        if (!input.Submitted)
        {
            to = calendar.DateOf(nowUtc);
            from = to.AddDays(-(ReportLimits.DefaultRangeDays - 1));
        }
        else
        {
            var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
            var parsedFrom = Parse(input.From, "first", "from", errors);
            var parsedTo = Parse(input.To, "last", "to", errors);

            if (errors.Count > 0)
            {
                return Result<ReportWindow>.Fail(AppError.Validation(errors, "Choose both dates of the range."));
            }

            from = parsedFrom!.Value;
            to = parsedTo!.Value;

            if (to < from)
            {
                errors["to"] = new[] { "The last day cannot be before the first day." };
            }
            else if (to.DayNumber - from.DayNumber + 1 > ReportLimits.MaxRangeDays)
            {
                errors["to"] = new[]
                {
                    $"The range can cover at most {ReportLimits.MaxRangeDays} days; this one covers {to.DayNumber - from.DayNumber + 1}."
                };
            }

            if (errors.Count > 0)
            {
                return Result<ReportWindow>.Fail(AppError.Validation(errors, errors["to"][0]));
            }
        }

        return Result<ReportWindow>.Ok(new ReportWindow(
            from, to, calendar.StartOfDayUtc(from), calendar.StartOfDayUtc(to.AddDays(1)), calendar));
    }

    private static DateOnly? Parse(string? text, string which, string field, Dictionary<string, string[]> errors)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            errors[field] = new[] { $"Choose the {which} day of the range." };
            return null;
        }

        if (!DateOnly.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            || date < Earliest
            || date > Latest)
        {
            errors[field] = new[] { $"The {which} day is not a valid date (use the format yyyy-mm-dd, from 2000 to 2100)." };
            return null;
        }

        return date;
    }
}

public sealed record ReportPreset(string Label, DateOnly From, DateOnly To);

/// <summary>The quick ranges the report pages offer next to the date fields, in the shop's calendar.</summary>
public static class ReportPresets
{
    public static IReadOnlyList<ReportPreset> For(DateOnly today)
    {
        var firstOfMonth = new DateOnly(today.Year, today.Month, 1);

        return new[]
        {
            new ReportPreset("Today", today, today),
            new ReportPreset("Last 7 days", today.AddDays(-6), today),
            new ReportPreset("Last 30 days", today.AddDays(-29), today),
            new ReportPreset("This month", firstOfMonth, today),
            new ReportPreset("Last month", firstOfMonth.AddMonths(-1), firstOfMonth.AddDays(-1))
        };
    }
}
