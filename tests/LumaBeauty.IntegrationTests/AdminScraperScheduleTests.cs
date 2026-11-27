using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Infrastructure.PriceScraping;
using LumaBeauty.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// The automatic price check: the schedule an administrator sets (/api/v1/admin/scraper/schedule) and the background
/// runner that reads every linked page when the schedule is due. The timer is off in the test host, so a test hands the
/// runner a "now" and sees what it does; the other shops' pages are scripted and nothing is ever fetched. The schedule is
/// one row and "run everything linked" acts on every link of the shop, so this class owns its database and each test
/// starts by putting the row (and, for the runner, the scraper) back to empty.
/// </summary>
public sealed class AdminScraperScheduleTests : AdminTestBase
{
    private const string Root = "/api/v1/admin/scraper";
    private const string ScheduleRoot = Root + "/schedule";

    // Every sign-in counts against the sign-in rate limit: one administrator serves all the tests of a host.
    private static readonly ConditionalWeakTable<LumaBeautyApiFixture, Task<(ApiSession Session, string UserId)>> AdminByHost = new();

    public AdminScraperScheduleTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private async Task<(ApiSession Session, string UserId)> AdminAsync() =>
        await AdminByHost.GetValue(Fixture, _ => NewAdminWithIdAsync());

    private async Task<(ApiSession Session, string UserId)> NewAdminWithIdAsync()
    {
        var (session, userId) = await NewLoggedInSessionAsync(admin: true);
        await session.RefreshCsrfAsync();
        return (session, userId);
    }

    private ScheduledScrapeRunner Runner => Fixture.Services.GetRequiredService<ScheduledScrapeRunner>();

    private static string Token() => Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();

    private static string ShopUrl() => $"https://shop.example/p/{Guid.NewGuid():N}";

    // ---------------------------------------------------------------- arrangement

    /// <summary>The schedule back to "never saved by anyone, off at 03:00, never ran" (the row is created when a test deleted it).</summary>
    private Task ResetScheduleAsync() =>
        ExecuteSqlAsync(
            "UPDATE ScraperSchedules SET Enabled = 0, TimeOfDayMinutes = 180, UpdatedAtUtc = SYSUTCDATETIME(), UpdatedBy = NULL, "
            + "LastRunStartedAtUtc = NULL, LastRunFinishedAtUtc = NULL, LastRunTotal = 0, LastRunDone = 0, LastRunFound = 0, "
            + "LastRunInterrupted = 0; "
            + "IF @@ROWCOUNT = 0 INSERT INTO ScraperSchedules "
            + "(Id, Enabled, TimeOfDayMinutes, UpdatedAtUtc, UpdatedBy, LastRunTotal, LastRunDone, LastRunFound, LastRunInterrupted) "
            + "VALUES (1, 0, 180, SYSUTCDATETIME(), NULL, 0, 0, 0, 0)");

    /// <summary>Other tests' links and readings would be read by a run: start the scraper from empty so counts are exact.</summary>
    private Task ClearScraperAsync() =>
        ExecuteSqlAsync("UPDATE CompetitorLinks SET LastPriceId = NULL; DELETE FROM CompetitorPrices; DELETE FROM CompetitorLinks;");

    private async Task<(ApiSession Admin, string UserId)> StartFromEmptyAsync()
    {
        await ClearScraperAsync();
        await ResetScheduleAsync();
        return await AdminAsync();
    }

    /// <summary>One product whose variants are SCH-{token}-{n}, priced as given.</summary>
    private async Task<string[]> NewVariantsAsync(ApiSession admin, params decimal[] prices)
    {
        var token = Token();
        var variants = prices.Select((price, index) => VariantPayload(null, $"SCH-{token}-{index}", price, 10)).ToArray();
        var product = await CreateProductAsync(admin, UniqueName("Serum"), prices.Min(), variants);
        var created = product["variants"]!.AsArray().ToDictionary(
            variant => variant!["sku"]!.GetValue<string>(), variant => variant!["id"]!.GetValue<string>());
        return prices.Select((_, index) => created[$"SCH-{token}-{index}"]).ToArray();
    }

    /// <summary>Links the variant to a new scripted page (the script sets what the page shows) and returns the address as stored.</summary>
    private async Task<string> LinkAsync(ApiSession admin, string variantId, Action<FakePriceFetcher, string> script)
    {
        var url = ShopUrl();
        script(Fixture.PriceFetcher, url);
        var response = await admin.SendAsync(HttpMethod.Put, $"{Root}/{variantId}/link", new { url });
        await BodyOfAsync(response, HttpStatusCode.OK);
        return FakePriceFetcher.Key(url);
    }

    private static void Shows(FakePriceFetcher fetcher, string url) => fetcher.Page(url, 90m);

    private static void Refuses(FakePriceFetcher fetcher, string url) => fetcher.Fails(url, PriceFetchStatus.Refused);

    private static async Task<JsonNode> BodyOfAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"expected {expected}, got {(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    private static DateTime UtcOf(JsonNode? node) =>
        DateTime.Parse(
            node!.GetValue<string>(),
            CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

    private static int MinutesOf(string time) => int.Parse(time[..2]) * 60 + int.Parse(time[3..]);

    /// <summary>
    /// A time of day twelve hours from now on the shop's clock: its next moment is nowhere near the present, and the one
    /// before it is just as far behind, so the test's own pace cannot decide whether a moment is due.
    /// </summary>
    private static string TimeFarFromNow() =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, StoreTimeZone.Zone).AddHours(12).ToString("HH:mm", CultureInfo.InvariantCulture);

    private static string TimeJustPassed() =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, StoreTimeZone.Zone).AddMinutes(-10).ToString("HH:mm", CultureInfo.InvariantCulture);

    private static async Task<JsonNode> OkScheduleAsync(HttpResponseMessage response) =>
        (await BodyOfAsync(response, HttpStatusCode.OK))["schedule"]!;

    private async Task<JsonNode> SaveAsync(ApiSession admin, bool enabled, string time) =>
        await OkScheduleAsync(await admin.SendAsync(HttpMethod.Put, ScheduleRoot, new { enabled, time }));

    private async Task<JsonNode> ReadAsync(ApiSession admin) =>
        await OkScheduleAsync(await admin.Client.GetAsync(ScheduleRoot));

    /// <summary>Switches the schedule on for <paramref name="time"/> and returns the moment of its first run, as the page names it.</summary>
    private async Task<DateTime> EnableAsync(ApiSession admin, string time) =>
        UtcOf((await SaveAsync(admin, true, time))["nextRunAtUtc"]);

    /// <summary>The run of the day after a moment, found as the page would name it.</summary>
    private static DateTime MomentAfter(DateTime moment, string time) =>
        ScraperScheduleRules.NextRunUtc(MinutesOf(time), moment.AddMinutes(1), StoreTimeZone.Zone);

    private async Task<bool> RunAsync(DateTime now, CancellationToken cancellationToken = default) =>
        await Runner.RunIfDueAsync(now, cancellationToken).WaitAsync(TimeSpan.FromSeconds(60), CancellationToken.None);

    private string[] RequestsSince(int before) => Fixture.PriceFetcher.Requests.Skip(before).ToArray();

    private async Task WaitForRequestAsync(string key, int after)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!RequestsSince(after).Contains(key))
        {
            Assert.True(DateTime.UtcNow < deadline, $"the runner never asked for {key}");
            await Task.Delay(20);
        }
    }

    private Task<decimal> PriceOfAsync(string variantId) =>
        ScalarAsync<decimal>("SELECT Price FROM ProductVariants WHERE Id = @id", ("@id", variantId));

    private Task<int> ReadingCountAsync(string variantId) =>
        ScalarAsync<int>("SELECT COUNT(*) FROM CompetitorPrices WHERE VariantId = @id", ("@id", variantId));

    private Task<string?> LinkErrorAsync(string variantId) =>
        ScalarAsync<string?>("SELECT LastError FROM CompetitorLinks WHERE VariantId = @id", ("@id", variantId));

    private Task<int> RowCountAsync() => ScalarAsync<int>("SELECT COUNT(*) FROM ScraperSchedules");

    /// <summary>The stored run record and schedule, as one comparable line.</summary>
    private Task<string> StoredRowAsync() =>
        ScalarAsync<string>(
            "SELECT CONCAT(Enabled, '|', TimeOfDayMinutes, '|', CONVERT(varchar(40), UpdatedAtUtc, 126), '|', UpdatedBy, '|', "
            + "CONVERT(varchar(40), LastRunStartedAtUtc, 126), '|', CONVERT(varchar(40), LastRunFinishedAtUtc, 126), '|', "
            + "LastRunTotal, '|', LastRunDone, '|', LastRunFound, '|', LastRunInterrupted) FROM ScraperSchedules WHERE Id = 1");

    // ---------------------------------------------------------------- who may use it

    [Fact]
    public async Task Only_an_administrator_may_use_the_schedule_and_a_forbidden_save_stores_nothing()
    {
        await ResetScheduleAsync();
        var (admin, _) = await AdminAsync();
        var customerSession = await NewLoggedInSessionAsync();
        var customer = customerSession.Session;
        await customer.RefreshCsrfAsync();
        var visitor = NewSession();
        await visitor.RefreshCsrfAsync();
        var before = await StoredRowAsync();

        var requests = new (HttpMethod Method, object? Body)[]
        {
            (HttpMethod.Get, null),
            (HttpMethod.Put, new { enabled = true, time = "07:45" })
        };

        foreach (var (method, body) in requests)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.SendAsync(method, ScheduleRoot, body)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await customer.SendAsync(method, ScheduleRoot, body)).StatusCode);
        }

        Assert.Equal(before, await StoredRowAsync());
        Assert.False((await ReadAsync(admin))["enabled"]!.GetValue<bool>());
    }

    // ---------------------------------------------------------------- saving and reading

    [Fact]
    public async Task With_no_stored_schedule_the_defaults_are_shown_and_a_save_creates_the_row_and_the_next_updates_it()
    {
        var (admin, _) = await AdminAsync();
        await ExecuteSqlAsync("DELETE FROM ScraperSchedules");

        var defaults = await ReadAsync(admin);
        Assert.False(defaults["enabled"]!.GetValue<bool>());
        Assert.Equal("03:00", defaults["time"]!.GetValue<string>());
        Assert.Null(defaults["nextRunAtUtc"]);
        Assert.Null(defaults["lastRun"]);
        Assert.False(string.IsNullOrWhiteSpace(defaults["timeZone"]!.GetValue<string>()));
        Assert.Equal(0, await RowCountAsync());

        var created = await SaveAsync(admin, true, "05:15");
        Assert.True(created["enabled"]!.GetValue<bool>());
        Assert.Equal("05:15", created["time"]!.GetValue<string>());
        Assert.NotNull(created["nextRunAtUtc"]);
        Assert.Null(created["lastRun"]);
        Assert.Equal(1, await RowCountAsync());
        Assert.Equal(315, await ScalarAsync<int>("SELECT TimeOfDayMinutes FROM ScraperSchedules"));

        var updated = await SaveAsync(admin, false, "22:40");
        Assert.False(updated["enabled"]!.GetValue<bool>());
        Assert.Equal("22:40", updated["time"]!.GetValue<string>());
        Assert.Null(updated["nextRunAtUtc"]);
        Assert.Equal(1, await RowCountAsync());
        Assert.Equal(1360, await ScalarAsync<int>("SELECT TimeOfDayMinutes FROM ScraperSchedules"));
        Assert.False(await ScalarAsync<bool>("SELECT Enabled FROM ScraperSchedules"));
    }

    [Fact]
    public async Task A_saved_schedule_names_its_next_run_on_the_shops_clock_and_remembers_who_saved_it()
    {
        await ResetScheduleAsync();
        var (admin, userId) = await AdminAsync();
        var time = TimeFarFromNow();

        var saved = await SaveAsync(admin, true, time);

        Assert.True(saved["enabled"]!.GetValue<bool>());
        Assert.Equal(time, saved["time"]!.GetValue<string>());
        Assert.False(string.IsNullOrWhiteSpace(saved["timeZone"]!.GetValue<string>()));
        var next = UtcOf(saved["nextRunAtUtc"]);
        Assert.InRange(next, DateTime.UtcNow, DateTime.UtcNow.AddHours(25));
        Assert.Equal(
            TimeSpan.Parse(time, CultureInfo.InvariantCulture),
            TimeZoneInfo.ConvertTimeFromUtc(next, StoreTimeZone.Zone).TimeOfDay);
        Assert.Null(saved["lastRun"]);

        var read = await ReadAsync(admin);
        Assert.Equal(saved["time"]!.GetValue<string>(), read["time"]!.GetValue<string>());
        Assert.Equal(saved["timeZone"]!.GetValue<string>(), read["timeZone"]!.GetValue<string>());
        Assert.Equal(next, UtcOf(read["nextRunAtUtc"]));
        Assert.Equal(userId, await ScalarAsync<string>("SELECT UpdatedBy FROM ScraperSchedules WHERE Id = 1"));

        // Switched off, the time is still remembered; there is just no next run.
        var off = await SaveAsync(admin, false, time);
        Assert.False(off["enabled"]!.GetValue<bool>());
        Assert.Equal(time, off["time"]!.GetValue<string>());
        Assert.Null(off["nextRunAtUtc"]);
        var offRead = await ReadAsync(admin);
        Assert.Equal(time, offRead["time"]!.GetValue<string>());
        Assert.Null(offRead["nextRunAtUtc"]);
    }

    [Theory]
    [InlineData("25:00")]
    [InlineData("3:00")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("03:00:00")]
    public async Task A_time_that_is_not_hh_mm_is_refused_on_its_own_field_and_nothing_is_stored(string? time)
    {
        await ResetScheduleAsync();
        await ExecuteSqlAsync("UPDATE ScraperSchedules SET Enabled = 1, TimeOfDayMinutes = 420, UpdatedBy = 'seed'");
        var (admin, _) = await AdminAsync();
        var before = await StoredRowAsync();

        var problem = await BodyOfAsync(
            await admin.SendAsync(HttpMethod.Put, ScheduleRoot, new { enabled = false, time }), HttpStatusCode.BadRequest);

        Assert.Equal("ValidationFailed", ErrorCodeOf(problem));
        Assert.NotEmpty(problem["errors"]!["time"]!.AsArray());
        Assert.Null(problem["errors"]!["enabled"]);
        Assert.Equal(before, await StoredRowAsync());
    }

    [Fact]
    public async Task A_missing_on_off_switch_is_refused_on_its_own_field_and_both_bad_fields_are_both_reported()
    {
        await ResetScheduleAsync();
        await ExecuteSqlAsync("UPDATE ScraperSchedules SET Enabled = 1, TimeOfDayMinutes = 420, UpdatedBy = 'seed'");
        var (admin, _) = await AdminAsync();
        var before = await StoredRowAsync();

        var noSwitch = await BodyOfAsync(
            await admin.SendAsync(HttpMethod.Put, ScheduleRoot, new { time = "04:00" }), HttpStatusCode.BadRequest);
        Assert.Equal("ValidationFailed", ErrorCodeOf(noSwitch));
        Assert.NotEmpty(noSwitch["errors"]!["enabled"]!.AsArray());
        Assert.Null(noSwitch["errors"]!["time"]);

        var neither = await BodyOfAsync(
            await admin.SendAsync(HttpMethod.Put, ScheduleRoot, new { time = "99:99" }), HttpStatusCode.BadRequest);
        Assert.Equal("ValidationFailed", ErrorCodeOf(neither));
        Assert.NotEmpty(neither["errors"]!["enabled"]!.AsArray());
        Assert.NotEmpty(neither["errors"]!["time"]!.AsArray());

        Assert.Equal(before, await StoredRowAsync());
    }

    [Fact]
    public async Task Saving_the_schedule_leaves_the_record_of_the_latest_run_alone()
    {
        await ResetScheduleAsync();
        await ExecuteSqlAsync(
            "UPDATE ScraperSchedules SET LastRunStartedAtUtc = '2026-11-18T01:00:05', LastRunFinishedAtUtc = '2026-11-18T01:03:00', "
            + "LastRunTotal = 4, LastRunDone = 3, LastRunFound = 2, LastRunInterrupted = 1");
        var (admin, _) = await AdminAsync();

        var saved = await SaveAsync(admin, true, TimeFarFromNow());
        var read = await ReadAsync(admin);

        foreach (var schedule in new[] { saved, read })
        {
            var lastRun = schedule["lastRun"]!;
            Assert.Equal(new DateTime(2026, 11, 18, 1, 0, 5), UtcOf(lastRun["startedAtUtc"]));
            Assert.Equal(new DateTime(2026, 11, 18, 1, 3, 0), UtcOf(lastRun["finishedAtUtc"]));
            Assert.Equal(4, lastRun["total"]!.GetValue<int>());
            Assert.Equal(3, lastRun["done"]!.GetValue<int>());
            Assert.Equal(2, lastRun["found"]!.GetValue<int>());
            Assert.True(lastRun["interrupted"]!.GetValue<bool>());
        }

        var stored = await ScalarAsync<string>(
            "SELECT CONCAT(LastRunTotal, '|', LastRunDone, '|', LastRunFound, '|', LastRunInterrupted, '|', "
            + "CONVERT(varchar(19), LastRunStartedAtUtc, 126), '|', CONVERT(varchar(19), LastRunFinishedAtUtc, 126)) FROM ScraperSchedules");
        Assert.Equal("4|3|2|1|2026-11-18T01:00:05|2026-11-18T01:03:00", stored);
    }

    // ---------------------------------------------------------------- the run

    [Fact]
    public async Task A_due_run_reads_each_linked_page_of_a_live_product_once_and_never_changes_a_price()
    {
        var (admin, _) = await StartFromEmptyAsync();
        var live = await NewVariantsAsync(admin, 100m, 100m, 100m);
        var shown = await LinkAsync(admin, live[0], Shows);
        var refused = await LinkAsync(admin, live[1], Refuses);
        // live[2] is never linked.
        var archived = (await NewVariantsAsync(admin, 100m))[0];
        var archivedAddress = await LinkAsync(admin, archived, Shows);
        await ExecuteSqlAsync(
            "UPDATE Products SET Status = 'Archived' WHERE Id = @id", ("@id", await ProductIdOfAsync(archived)));

        var moment = await EnableAsync(admin, TimeFarFromNow());
        var now = moment.AddMinutes(5);
        var before = Fixture.PriceFetcher.Requests.Count;

        Assert.True(await RunAsync(now));

        Assert.Equal(new[] { shown, refused }.Order().ToArray(), RequestsSince(before).Order().ToArray());
        Assert.DoesNotContain(archivedAddress, RequestsSince(before));

        var lastRun = (await ReadAsync(admin))["lastRun"]!;
        Assert.Equal(2, lastRun["total"]!.GetValue<int>());
        Assert.Equal(2, lastRun["done"]!.GetValue<int>());
        Assert.Equal(1, lastRun["found"]!.GetValue<int>());
        Assert.False(lastRun["interrupted"]!.GetValue<bool>());
        Assert.NotNull(lastRun["finishedAtUtc"]);
        Assert.Equal(now, UtcOf(lastRun["startedAtUtc"]), TimeSpan.FromMilliseconds(1));

        Assert.Equal(1, await ReadingCountAsync(live[0]));
        Assert.Equal(0, await ReadingCountAsync(live[1]));
        Assert.Equal(1, await ScalarAsync<int>("SELECT COUNT(*) FROM CompetitorPrices"));
        Assert.Null(await LinkErrorAsync(live[0]));
        Assert.False(string.IsNullOrWhiteSpace(await LinkErrorAsync(live[1])));

        // A run only reads: the shop's prices are what they were, and nothing was applied.
        foreach (var variant in live.Append(archived))
        {
            Assert.Equal(100m, await PriceOfAsync(variant));
        }

        Assert.Equal(0, await ScalarAsync<int>("SELECT COUNT(*) FROM CompetitorPrices WHERE AppliedAtUtc IS NOT NULL"));
    }

    [Fact]
    public async Task A_run_with_nothing_linked_ends_cleanly_with_an_empty_record()
    {
        var (admin, _) = await StartFromEmptyAsync();
        var moment = await EnableAsync(admin, TimeFarFromNow());

        Assert.True(await RunAsync(moment.AddMinutes(5)));

        var lastRun = (await ReadAsync(admin))["lastRun"]!;
        Assert.Equal(0, lastRun["total"]!.GetValue<int>());
        Assert.Equal(0, lastRun["done"]!.GetValue<int>());
        Assert.Equal(0, lastRun["found"]!.GetValue<int>());
        Assert.False(lastRun["interrupted"]!.GetValue<bool>());
        Assert.NotNull(lastRun["finishedAtUtc"]);
    }

    [Fact]
    public async Task Nothing_runs_while_the_schedule_is_off_before_its_moment_after_the_catch_up_or_for_a_moment_that_came_before_it_was_saved()
    {
        var (admin, _) = await StartFromEmptyAsync();
        var variant = (await NewVariantsAsync(admin, 100m))[0];
        await LinkAsync(admin, variant, Shows);
        var before = Fixture.PriceFetcher.Requests.Count;
        var time = TimeFarFromNow();

        // Off: the moment passes unnoticed.
        var moment = await EnableAsync(admin, time);
        await SaveAsync(admin, false, time);
        Assert.False(await RunAsync(moment.AddMinutes(5)));

        // On again: not before the moment, and not once the catch-up hour has gone.
        Assert.Equal(moment, await EnableAsync(admin, time));
        Assert.False(await RunAsync(moment.AddSeconds(-1)));
        Assert.False(await RunAsync(moment.AddMinutes(61)));
        Assert.False(await RunAsync(moment.AddHours(6)));

        // Saved at ten minutes past the time: that moment is not this schedule's run, though it is well inside the catch-up.
        var justPassed = TimeJustPassed();
        var upcoming = await EnableAsync(admin, justPassed);
        Assert.False(await RunAsync(DateTime.UtcNow));

        Assert.Empty(RequestsSince(before));
        Assert.Null((await ReadAsync(admin))["lastRun"]);
        Assert.Equal(0, await ReadingCountAsync(variant));

        // The same schedule does run at its next moment: the refusals above were about the moments, not about the setup.
        Assert.True(await RunAsync(upcoming.AddMinutes(5)));
        Assert.Single(RequestsSince(before));
    }

    [Fact]
    public async Task A_moment_is_run_once_and_the_next_day_is_a_new_moment()
    {
        var (admin, _) = await StartFromEmptyAsync();
        var variant = (await NewVariantsAsync(admin, 100m))[0];
        var address = await LinkAsync(admin, variant, Shows);
        var time = TimeFarFromNow();
        var moment = await EnableAsync(admin, time);
        var before = Fixture.PriceFetcher.Requests.Count;

        Assert.True(await RunAsync(moment.AddMinutes(5)));
        Assert.False(await RunAsync(moment.AddMinutes(5)));
        Assert.False(await RunAsync(moment.AddMinutes(8)));
        Assert.False(await RunAsync(moment));
        Assert.Equal(new[] { address }, RequestsSince(before));

        var tomorrow = MomentAfter(moment, time);
        Assert.InRange((tomorrow - moment).TotalHours, 23, 25);
        Assert.False(await RunAsync(tomorrow.AddSeconds(-1)));

        Assert.True(await RunAsync(tomorrow.AddMinutes(5)));
        Assert.Equal(new[] { address, address }, RequestsSince(before));
        Assert.Equal(2, await ReadingCountAsync(variant));
        Assert.Equal(tomorrow.AddMinutes(5), UtcOf((await ReadAsync(admin))["lastRun"]!["startedAtUtc"]), TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public async Task Two_runners_that_start_together_for_one_moment_run_it_once()
    {
        var (admin, _) = await StartFromEmptyAsync();
        var variants = await NewVariantsAsync(admin, 100m, 100m, 100m);
        var addresses = new List<string>();
        foreach (var variant in variants)
        {
            addresses.Add(await LinkAsync(admin, variant, Shows));
        }

        var time = TimeFarFromNow();
        var moment = await EnableAsync(admin, time);
        const int days = 3;
        var before = Fixture.PriceFetcher.Requests.Count;

        for (var day = 0; day < days; day++)
        {
            var now = moment.AddMinutes(5);
            var gate = new TaskCompletionSource();
            var runs = Enumerable.Range(0, 2)
                .Select(_ => Task.Run(async () =>
                {
                    await gate.Task;
                    return await Runner.RunIfDueAsync(now, CancellationToken.None);
                }))
                .ToArray();
            gate.SetResult();

            var results = await Task.WhenAll(runs).WaitAsync(TimeSpan.FromSeconds(60));

            Assert.Equal(1, results.Count(ran => ran));
            moment = MomentAfter(moment, time);
        }

        // Every page was read once per day, never twice for a moment.
        var requested = RequestsSince(before);
        Assert.Equal(days * addresses.Count, requested.Length);
        foreach (var address in addresses)
        {
            Assert.Equal(days, requested.Count(request => request == address));
        }
    }

    [Fact]
    public async Task A_host_that_stops_mid_run_ends_it_as_interrupted_with_the_pages_it_did_read()
    {
        var (admin, _) = await StartFromEmptyAsync();
        // The pages are read in SKU order: the first answers, the second never does, the third must not be reached.
        var variants = await NewVariantsAsync(admin, 100m, 100m, 100m);
        var first = await LinkAsync(admin, variants[0], Shows);
        var hanging = await LinkAsync(admin, variants[1], (fetcher, url) => fetcher.Hangs(url));
        var third = await LinkAsync(admin, variants[2], Shows);
        var moment = await EnableAsync(admin, TimeFarFromNow());
        var now = moment.AddMinutes(5);
        var before = Fixture.PriceFetcher.Requests.Count;

        using var stopping = new CancellationTokenSource();
        var run = Runner.RunIfDueAsync(now, stopping.Token);
        await WaitForRequestAsync(hanging, before);
        stopping.Cancel();

        // The runner takes a stop as the end of the run, not as a failure of the host.
        Assert.True(await run.WaitAsync(TimeSpan.FromSeconds(30)));

        var lastRun = (await ReadAsync(admin))["lastRun"]!;
        Assert.True(lastRun["interrupted"]!.GetValue<bool>());
        Assert.NotNull(lastRun["finishedAtUtc"]);
        Assert.Equal(3, lastRun["total"]!.GetValue<int>());
        Assert.Equal(1, lastRun["done"]!.GetValue<int>());
        Assert.Equal(1, lastRun["found"]!.GetValue<int>());
        Assert.Equal(new[] { first, hanging }, RequestsSince(before));
        Assert.DoesNotContain(third, RequestsSince(before));
        Assert.Equal(1, await ReadingCountAsync(variants[0]));
        Assert.Equal(0, await ReadingCountAsync(variants[2]));

        // The moment was taken: the next look does not start it again.
        Assert.False(await RunAsync(now.AddMinutes(1)));
    }

    // ---------------------------------------------------------------- a run that never reported its end

    [Fact]
    public async Task A_run_left_unfinished_by_a_stopped_host_is_closed_as_interrupted_and_nothing_else_is_touched()
    {
        var (admin, _) = await AdminAsync();

        // Never ran: nothing to close.
        await ResetScheduleAsync();
        var untouched = await StoredRowAsync();
        await Runner.AbandonUnfinishedRunAsync(CancellationToken.None);
        Assert.Equal(untouched, await StoredRowAsync());
        Assert.Null((await ReadAsync(admin))["lastRun"]);

        // A finished run stays as it ended.
        await ExecuteSqlAsync(
            "UPDATE ScraperSchedules SET LastRunStartedAtUtc = '2026-11-18T01:00:05', LastRunFinishedAtUtc = '2026-11-18T01:03:00', "
            + "LastRunTotal = 4, LastRunDone = 4, LastRunFound = 3, LastRunInterrupted = 0");
        var finished = await StoredRowAsync();
        await Runner.AbandonUnfinishedRunAsync(CancellationToken.None);
        Assert.Equal(finished, await StoredRowAsync());
        Assert.False((await ReadAsync(admin))["lastRun"]!["interrupted"]!.GetValue<bool>());

        // A run that started and never ended is closed, keeping what it had read.
        await ExecuteSqlAsync(
            "UPDATE ScraperSchedules SET LastRunStartedAtUtc = DATEADD(MINUTE, -30, SYSUTCDATETIME()), LastRunFinishedAtUtc = NULL, "
            + "LastRunTotal = 5, LastRunDone = 2, LastRunFound = 1, LastRunInterrupted = 0");
        var running = (await ReadAsync(admin))["lastRun"]!;
        Assert.Null(running["finishedAtUtc"]);

        var enabledBefore = await ScalarAsync<bool>("SELECT Enabled FROM ScraperSchedules");
        var startedBefore = UtcOf(running["startedAtUtc"]);
        await Runner.AbandonUnfinishedRunAsync(CancellationToken.None);

        var closed = (await ReadAsync(admin))["lastRun"]!;
        Assert.True(closed["interrupted"]!.GetValue<bool>());
        Assert.NotNull(closed["finishedAtUtc"]);
        Assert.InRange(UtcOf(closed["finishedAtUtc"]), DateTime.UtcNow.AddMinutes(-2), DateTime.UtcNow.AddMinutes(2));
        Assert.Equal(startedBefore, UtcOf(closed["startedAtUtc"]));
        Assert.Equal(5, closed["total"]!.GetValue<int>());
        Assert.Equal(2, closed["done"]!.GetValue<int>());
        Assert.Equal(1, closed["found"]!.GetValue<int>());
        Assert.Equal(enabledBefore, await ScalarAsync<bool>("SELECT Enabled FROM ScraperSchedules"));

        // Closing it twice changes nothing the second time.
        var once = await StoredRowAsync();
        await Runner.AbandonUnfinishedRunAsync(CancellationToken.None);
        Assert.Equal(once, await StoredRowAsync());
    }
}
