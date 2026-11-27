using System.Globalization;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;

namespace LumaBeauty.UnitTests;

/// <summary>
/// When the automatic price check fires. The shop's day is Cairo's: UTC+2 in winter, UTC+3 in summer, with the clocks
/// jumping forward at 00:00 on Fri 24 Apr 2026 (that day has no 00:00-00:59) and back at 24:00 on Thu 29 Oct 2026
/// (23:00-23:59 of that day happen twice). Every expected instant below was worked out by hand from those facts, not
/// from the rules' own arithmetic.
/// </summary>
public sealed class ScraperScheduleRulesTests
{
    private static readonly TimeZoneInfo Cairo = StoreTimeZone.Zone;

    private static DateTime Utc(string iso) =>
        DateTime.Parse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

    private static int Minutes(int hours, int minutes) => hours * 60 + minutes;

    private static DateTime LocalOf(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(utc, Cairo);

    /// <summary>The expected moments below are Cairo's; a machine that cannot supply that zone must say so, not pass or fail by luck.</summary>
    private static void RequireCairoTimeZone()
    {
        var offsets = new[]
        {
            (Utc("2026-01-15T12:00:00Z"), 2), (Utc("2026-07-15T12:00:00Z"), 3),
            (Utc("2026-04-23T21:59:59Z"), 2), (Utc("2026-04-23T22:00:00Z"), 3),
            (Utc("2026-10-29T20:59:59Z"), 3), (Utc("2026-10-29T21:00:00Z"), 2)
        };

        Assert.True(
            offsets.All(entry => Cairo.GetUtcOffset(entry.Item1) == TimeSpan.FromHours(entry.Item2)),
            "These tests need the store time zone (Africa/Cairo with its 2026 daylight-saving dates) on this machine.");
    }

    private static ScraperScheduleState Saved(
        int minutes,
        string savedAt = "2026-11-10T00:00:00Z",
        bool enabled = true,
        ScraperRunDto? lastRun = null) =>
        new(enabled, minutes, Utc(savedAt), lastRun);

    private static ScraperRunDto RunStarted(string startedAt) => new(Utc(startedAt), null, 0, 0, 0, false);

    // ---------------------------------------------------------------- the time of day

    [Theory]
    [InlineData("00:00", 0)]
    [InlineData("03:00", 180)]
    [InlineData("09:05", 545)]
    [InlineData("23:59", 1439)]
    public void A_time_is_two_digits_of_hours_and_two_of_minutes_on_a_24_hour_clock(string text, int expected)
    {
        Assert.True(ScraperScheduleRules.TryParseTime(text, out var minutes));
        Assert.Equal(expected, minutes);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("3:00")]
    [InlineData("03:0")]
    [InlineData("24:00")]
    [InlineData("12:60")]
    [InlineData("12:00:00")]
    [InlineData("ab:cd")]
    [InlineData("12.30")]
    [InlineData(" 3:00")]
    [InlineData("-1:00")]
    [InlineData("+1:30")]
    [InlineData("\u0661\u0662:\u0663\u0660")]
    public void Anything_else_is_not_a_time_of_day(string? text)
    {
        Assert.False(ScraperScheduleRules.TryParseTime(text, out var minutes));
        Assert.Equal(0, minutes);
    }

    [Fact]
    public void Every_minute_of_the_day_formats_as_hh_mm_and_reads_back()
    {
        for (var minute = 0; minute < 24 * 60; minute++)
        {
            var text = ScraperScheduleRules.FormatTime(minute);

            Assert.Matches("^[0-2][0-9]:[0-5][0-9]$", text);
            Assert.True(ScraperScheduleRules.TryParseTime(text, out var back), text);
            Assert.Equal(minute, back);
        }
    }

    // ---------------------------------------------------------------- an ordinary day

    [Theory]
    // Winter, 03:00 is 01:00Z.
    [InlineData("2026-11-19T12:00:00Z", 180, "2026-11-19T01:00:00Z", "2026-11-20T01:00:00Z")]
    [InlineData("2026-11-19T01:00:00Z", 180, "2026-11-19T01:00:00Z", "2026-11-20T01:00:00Z")]
    [InlineData("2026-11-19T00:59:59Z", 180, "2026-11-18T01:00:00Z", "2026-11-19T01:00:00Z")]
    [InlineData("2026-11-19T01:00:01Z", 180, "2026-11-19T01:00:00Z", "2026-11-20T01:00:00Z")]
    // The shop's day is not the UTC day: 22:30Z on the 18th is 00:30 on the 19th.
    [InlineData("2026-11-18T22:30:00Z", 30, "2026-11-18T22:30:00Z", "2026-11-19T22:30:00Z")]
    [InlineData("2026-11-18T22:29:59Z", 30, "2026-11-17T22:30:00Z", "2026-11-18T22:30:00Z")]
    [InlineData("2026-11-19T21:30:00Z", 1410, "2026-11-19T21:30:00Z", "2026-11-20T21:30:00Z")]
    [InlineData("2026-11-19T21:45:00Z", 1410, "2026-11-19T21:30:00Z", "2026-11-20T21:30:00Z")]
    // Summer, 03:00 is 00:00Z and 06:30 is 03:30Z.
    [InlineData("2026-07-15T12:00:00Z", 180, "2026-07-15T00:00:00Z", "2026-07-16T00:00:00Z")]
    [InlineData("2026-07-14T23:59:59Z", 180, "2026-07-14T00:00:00Z", "2026-07-15T00:00:00Z")]
    [InlineData("2026-07-15T03:30:00Z", 390, "2026-07-15T03:30:00Z", "2026-07-16T03:30:00Z")]
    [InlineData("2026-07-15T20:30:00Z", 1410, "2026-07-15T20:30:00Z", "2026-07-16T20:30:00Z")]
    public void The_latest_moment_is_at_or_before_now_and_the_next_is_strictly_after(
        string now, int minutes, string latest, string next)
    {
        RequireCairoTimeZone();

        Assert.Equal(Utc(latest), ScraperScheduleRules.LatestRunUtc(minutes, Utc(now), Cairo));
        Assert.Equal(Utc(next), ScraperScheduleRules.NextRunUtc(minutes, Utc(now), Cairo));
    }

    // ---------------------------------------------------------------- the days the clocks move

    [Theory]
    // Spring: 00:30 does not exist on 24 Apr; the run is when the standard-time clock reads it (22:30Z, 01:30 on the new clock).
    [InlineData(30, "2026-04-22T00:00:00Z", "2026-04-22T22:30:00Z;2026-04-23T22:30:00Z;2026-04-24T21:30:00Z;2026-04-25T21:30:00Z")]
    [InlineData(0, "2026-04-22T00:00:00Z", "2026-04-22T22:00:00Z;2026-04-23T22:00:00Z;2026-04-24T21:00:00Z;2026-04-25T21:00:00Z")]
    // 01:00 exists on the 24th (it is the first minute after the jump).
    [InlineData(60, "2026-04-22T12:00:00Z", "2026-04-22T23:00:00Z;2026-04-23T22:00:00Z;2026-04-24T22:00:00Z")]
    [InlineData(180, "2026-04-22T12:00:00Z", "2026-04-23T01:00:00Z;2026-04-24T00:00:00Z;2026-04-25T00:00:00Z;2026-04-26T00:00:00Z")]
    // Autumn: 23:30 happens twice on 29 Oct (20:30Z and 21:30Z); the run is the later one.
    [InlineData(1410, "2026-10-27T12:00:00Z", "2026-10-27T20:30:00Z;2026-10-28T20:30:00Z;2026-10-29T21:30:00Z;2026-10-30T21:30:00Z")]
    [InlineData(1380, "2026-10-27T12:00:00Z", "2026-10-27T20:00:00Z;2026-10-28T20:00:00Z;2026-10-29T21:00:00Z;2026-10-30T21:00:00Z")]
    [InlineData(180, "2026-10-27T12:00:00Z", "2026-10-28T00:00:00Z;2026-10-29T00:00:00Z;2026-10-30T01:00:00Z;2026-10-31T01:00:00Z")]
    [InlineData(30, "2026-10-27T12:00:00Z", "2026-10-27T21:30:00Z;2026-10-28T21:30:00Z;2026-10-29T22:30:00Z;2026-10-30T22:30:00Z")]
    public void Every_shop_day_has_exactly_one_moment_even_when_the_clocks_move(int minutes, string from, string expectedMoments)
    {
        RequireCairoTimeZone();
        var expected = expectedMoments.Split(';').Select(Utc).ToArray();

        var moments = new List<DateTime>();
        var at = Utc(from);
        foreach (var _ in expected)
        {
            at = ScraperScheduleRules.NextRunUtc(minutes, at, Cairo);
            moments.Add(at);
        }

        Assert.Equal(expected, moments);

        for (var index = 0; index < moments.Count; index++)
        {
            var moment = moments[index];
            var oneSecondBefore = moment.AddSeconds(-1);

            // The moment belongs to itself, and nothing between it and the one before fires.
            Assert.Equal(moment, ScraperScheduleRules.LatestRunUtc(minutes, moment, Cairo));
            Assert.Equal(moment, ScraperScheduleRules.NextRunUtc(minutes, oneSecondBefore, Cairo));
            if (index > 0)
            {
                Assert.Equal(moments[index - 1], ScraperScheduleRules.LatestRunUtc(minutes, oneSecondBefore, Cairo));

                // One moment per shop day: consecutive calendar days, 23 to 25 hours apart.
                Assert.Equal(LocalOf(moments[index - 1]).Date.AddDays(1), LocalOf(moment).Date);
                Assert.InRange((moment - moments[index - 1]).TotalHours, 23, 25);
            }
        }
    }

    [Fact]
    public void A_time_that_happens_twice_runs_at_the_later_one_and_not_at_the_earlier()
    {
        RequireCairoTimeZone();
        const int half_past_eleven = 23 * 60 + 30;
        var first = Utc("2026-10-29T20:30:00Z");
        var second = Utc("2026-10-29T21:30:00Z");

        // 23:30 on the shop's clock reads the same at both instants.
        Assert.Equal(LocalOf(first).TimeOfDay, LocalOf(second).TimeOfDay);

        Assert.Equal(second, ScraperScheduleRules.NextRunUtc(half_past_eleven, first, Cairo));
        Assert.Equal(Utc("2026-10-28T20:30:00Z"), ScraperScheduleRules.LatestRunUtc(half_past_eleven, first, Cairo));
        Assert.Equal(second, ScraperScheduleRules.LatestRunUtc(half_past_eleven, second, Cairo));

        var state = Saved(half_past_eleven, "2026-10-01T00:00:00Z");
        Assert.Null(ScraperScheduleRules.DueRunUtc(state, first.AddMinutes(10), Cairo));
        Assert.Equal(second, ScraperScheduleRules.DueRunUtc(state, second.AddMinutes(10), Cairo));
    }

    [Fact]
    public void A_time_that_does_not_exist_that_day_is_due_when_the_standard_time_clock_reads_it()
    {
        RequireCairoTimeZone();
        var state = Saved(30, "2026-04-20T00:00:00Z");
        var moment = Utc("2026-04-23T22:30:00Z");

        // On the new clock that is 01:30 on Fri 24 Apr.
        Assert.Equal(new DateTime(2026, 4, 24, 1, 30, 0), LocalOf(moment));
        Assert.Null(ScraperScheduleRules.DueRunUtc(state, moment.AddSeconds(-1), Cairo));
        Assert.Equal(moment, ScraperScheduleRules.DueRunUtc(state, moment, Cairo));
        Assert.Equal(moment, ScraperScheduleRules.DueRunUtc(state, moment.AddMinutes(10), Cairo));
    }

    // ---------------------------------------------------------------- when a run is due

    [Fact]
    public void A_schedule_that_is_off_is_never_due()
    {
        RequireCairoTimeZone();
        var state = Saved(180, enabled: false);

        Assert.Null(ScraperScheduleRules.DueRunUtc(state, Utc("2026-11-19T01:00:00Z"), Cairo));
        Assert.Null(ScraperScheduleRules.DueRunUtc(state, Utc("2026-11-19T01:30:00Z"), Cairo));
    }

    [Fact]
    public void A_run_is_due_from_its_moment_until_the_catch_up_window_closes()
    {
        RequireCairoTimeZone();
        var state = Saved(180);
        var moment = Utc("2026-11-19T01:00:00Z");

        Assert.Equal(ScraperScheduleRules.CatchUp, TimeSpan.FromHours(1));
        Assert.Null(ScraperScheduleRules.DueRunUtc(state, moment.AddSeconds(-1), Cairo));
        Assert.Equal(moment, ScraperScheduleRules.DueRunUtc(state, moment, Cairo));
        Assert.Equal(moment, ScraperScheduleRules.DueRunUtc(state, moment.AddMinutes(30), Cairo));
        Assert.Equal(moment, ScraperScheduleRules.DueRunUtc(state, moment + ScraperScheduleRules.CatchUp, Cairo));

        // Later than that the moment is let go: a check at an hour nobody chose is worse than a missed one.
        Assert.Null(ScraperScheduleRules.DueRunUtc(state, moment + ScraperScheduleRules.CatchUp + TimeSpan.FromSeconds(1), Cairo));
        Assert.Null(ScraperScheduleRules.DueRunUtc(state, moment.AddMinutes(61), Cairo));
        Assert.Null(ScraperScheduleRules.DueRunUtc(state, moment.AddHours(12), Cairo));
    }

    [Fact]
    public void A_moment_that_came_before_the_schedule_was_saved_is_never_run()
    {
        RequireCairoTimeZone();
        var moment = Utc("2026-11-19T01:00:00Z");
        var now = moment.AddMinutes(20);

        // Saved at 03:10 on the shop's clock: the 03:00 of that day is not its run.
        Assert.Null(ScraperScheduleRules.DueRunUtc(Saved(180, "2026-11-19T01:10:00Z"), now, Cairo));
        // Saved at exactly the moment: still not after it.
        Assert.Null(ScraperScheduleRules.DueRunUtc(Saved(180, "2026-11-19T01:00:00Z"), now, Cairo));
        // Saved just before the moment: the moment is the schedule's first run.
        Assert.Equal(moment, ScraperScheduleRules.DueRunUtc(Saved(180, "2026-11-19T00:59:59Z"), now, Cairo));
        Assert.Equal(moment, ScraperScheduleRules.DueRunUtc(Saved(180, "2026-11-19T00:10:00Z"), now, Cairo));
    }

    [Fact]
    public void A_schedule_that_was_never_saved_has_no_saved_moment_to_wait_for()
    {
        RequireCairoTimeZone();
        var state = new ScraperScheduleState(true, 180, null, null);

        Assert.Equal(Utc("2026-11-19T01:00:00Z"), ScraperScheduleRules.DueRunUtc(state, Utc("2026-11-19T01:05:00Z"), Cairo));
    }

    [Fact]
    public void A_moment_is_run_once_but_the_next_day_is_a_new_moment()
    {
        RequireCairoTimeZone();
        var moment = Utc("2026-11-19T01:00:00Z");
        var now = moment.AddMinutes(5);

        // Started for this very moment (whenever inside it), finished or not: taken.
        Assert.Null(ScraperScheduleRules.DueRunUtc(Saved(180, lastRun: RunStarted("2026-11-19T01:00:00Z")), now, Cairo));
        Assert.Null(ScraperScheduleRules.DueRunUtc(Saved(180, lastRun: RunStarted("2026-11-19T01:05:00Z")), now, Cairo));
        Assert.Null(ScraperScheduleRules.DueRunUtc(
            Saved(180, lastRun: new ScraperRunDto(Utc("2026-11-19T01:00:01Z"), Utc("2026-11-19T01:02:00Z"), 4, 4, 3, false)),
            now,
            Cairo));

        // Started for an earlier moment (yesterday's, a little late, or a millisecond short of this one): due again.
        Assert.Equal(moment, ScraperScheduleRules.DueRunUtc(Saved(180, lastRun: RunStarted("2026-11-18T01:05:00Z")), now, Cairo));
        Assert.Equal(moment, ScraperScheduleRules.DueRunUtc(Saved(180, lastRun: RunStarted("2026-11-18T23:00:00Z")), now, Cairo));
        Assert.Equal(
            moment,
            ScraperScheduleRules.DueRunUtc(Saved(180, lastRun: RunStarted("2026-11-19T00:59:59.999Z")), now, Cairo));

        // The day after, the same run record belongs to yesterday's moment.
        var tomorrow = moment.AddDays(1);
        Assert.Equal(
            tomorrow,
            ScraperScheduleRules.DueRunUtc(Saved(180, lastRun: RunStarted("2026-11-19T01:05:00Z")), tomorrow.AddMinutes(5), Cairo));
    }

    public static TheoryData<int, string, string> PredictedMoments() => new()
    {
        { 180, "2026-11-19T12:00:00Z", "2026-11-10T00:00:00Z" },
        { 0, "2026-04-20T09:13:00Z", "2026-04-01T00:00:00Z" },
        { 30, "2026-04-23T21:00:00Z", "2026-04-22T00:00:00Z" },
        { 30, "2026-04-23T22:10:00Z", "2026-04-23T22:09:00Z" },
        { 60, "2026-04-23T21:30:00Z", "2026-03-01T00:00:00Z" },
        { 390, "2026-07-15T03:30:00Z", "2026-07-01T00:00:00Z" },
        { 1410, "2026-10-29T20:45:00Z", "2026-10-01T00:00:00Z" },
        { 1380, "2026-10-29T21:30:00Z", "2026-10-29T21:10:00Z" },
        { 1439, "2026-10-29T21:59:00Z", "2026-09-01T00:00:00Z" },
        { 1439, "2026-12-31T22:00:00Z", "2026-12-01T00:00:00Z" },
        { 545, "2027-01-01T05:44:59Z", "2026-12-31T23:00:00Z" }
    };

    [Theory]
    [MemberData(nameof(PredictedMoments))]
    public void What_the_page_calls_next_is_what_becomes_due(int minutes, string now, string savedAt)
    {
        RequireCairoTimeZone();
        var state = Saved(minutes, savedAt);

        var described = ScraperScheduleRules.Describe(state, Utc(now), Cairo);
        Assert.True(described.NextRunAtUtc.HasValue);
        var next = described.NextRunAtUtc.Value;

        Assert.True(next > Utc(now));
        Assert.Equal(next, ScraperScheduleRules.DueRunUtc(state, next, Cairo));
        Assert.Null(ScraperScheduleRules.DueRunUtc(state, next.AddSeconds(-1), Cairo));
        Assert.Equal(next, ScraperScheduleRules.DueRunUtc(state, next.AddMinutes(59), Cairo));

        // And once that run has started, the page names the day after.
        var started = Saved(minutes, savedAt, lastRun: RunStarted(next.ToString("O", CultureInfo.InvariantCulture)));
        Assert.Null(ScraperScheduleRules.DueRunUtc(started, next, Cairo));
        Assert.Equal(
            ScraperScheduleRules.NextRunUtc(minutes, next, Cairo),
            ScraperScheduleRules.Describe(started, next, Cairo).NextRunAtUtc);
    }

    // ---------------------------------------------------------------- what the page shows

    [Fact]
    public void A_schedule_that_is_off_shows_its_time_and_no_next_run()
    {
        var lastRun = new ScraperRunDto(Utc("2026-11-18T01:00:05Z"), Utc("2026-11-18T01:04:00Z"), 6, 6, 5, false);

        var described = ScraperScheduleRules.Describe(
            new ScraperScheduleState(false, 545, Utc("2026-11-10T00:00:00Z"), lastRun), Utc("2026-11-19T12:00:00Z"), Cairo);

        Assert.False(described.Enabled);
        Assert.Equal("09:05", described.Time);
        Assert.Null(described.NextRunAtUtc);
        Assert.Equal(lastRun, described.LastRun);
    }

    [Fact]
    public void A_schedule_that_is_on_shows_its_next_run()
    {
        RequireCairoTimeZone();

        var described = ScraperScheduleRules.Describe(Saved(545), Utc("2026-11-19T12:00:00Z"), Cairo);

        Assert.True(described.Enabled);
        Assert.Equal("09:05", described.Time);
        Assert.Equal(Utc("2026-11-20T07:05:00Z"), described.NextRunAtUtc);
        Assert.Null(described.LastRun);
    }

    [Fact]
    public void The_zone_is_named_the_way_a_browser_names_it_whichever_id_the_host_found_it_by()
    {
        RequireCairoTimeZone();

        // The administration client formats the next run with this name (Intl.DateTimeFormat): a Windows id would throw there.
        Assert.Equal("Africa/Cairo", ScraperScheduleRules.ZoneName(TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo")));
        Assert.Equal("Africa/Cairo", ScraperScheduleRules.ZoneName(TimeZoneInfo.FindSystemTimeZoneById("Egypt Standard Time")));
        Assert.Equal("Africa/Cairo", ScraperScheduleRules.Describe(Saved(180), Utc("2026-11-19T12:00:00Z"), Cairo).TimeZone);
    }
}
