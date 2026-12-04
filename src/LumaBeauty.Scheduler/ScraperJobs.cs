using System.Globalization;
using Hangfire;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Checkout;
using LumaBeauty.Application.Common;
using LumaBeauty.Infrastructure.PriceScraping;

namespace LumaBeauty.Scheduler;

/// <summary>
/// The Hangfire jobs behind the Scraper tab's daily schedule. The tab keeps the standing instruction (on or off, which
/// time of the shop's day) in the database; <see cref="CheckScheduleAsync"/> looks at it every minute and, when a run is
/// due, hands the long part to <see cref="RunAsync"/> as a job of its own, so the dashboard shows each run with its duration
/// and a run in progress never delays the next look at the schedule.
/// </summary>
public sealed class ScraperJobs
{
    public const string ScheduleCheckJobId = "scraper-schedule-check";

    private readonly ScheduledScrapeRunner _runner;
    private readonly IClock _clock;
    private readonly IBackgroundJobClient _jobs;
    private readonly IScraperScheduleStore _schedule;
    private readonly IEmailSender _email;
    private readonly OrderNotificationSettings _owner;

    public ScraperJobs(
        ScheduledScrapeRunner runner,
        IClock clock,
        IBackgroundJobClient jobs,
        IScraperScheduleStore schedule,
        IEmailSender email,
        OrderNotificationSettings owner)
    {
        _runner = runner;
        _clock = clock;
        _jobs = jobs;
        _schedule = schedule;
        _email = email;
        _owner = owner;
    }

    /// <summary>
    /// Claims the run that is due, if any. The claim is one atomic database update, so a second look (or a second
    /// scheduler) never starts the same moment twice.
    /// </summary>
    public async Task CheckScheduleAsync(CancellationToken cancellationToken)
    {
        if (await _runner.TryStartDueRunAsync(_clock.UtcNow, cancellationToken))
        {
            _jobs.Enqueue<ScraperJobs>(jobs => jobs.RunAsync(CancellationToken.None));
        }
    }

    /// <summary>
    /// Reads every linked page, records the outcome on the schedule and emails the summary to the shop owner. Never
    /// retried: the run records its own failure (and a failed page is just a page without a price), and a retry would
    /// read every shop's pages a second time.
    /// </summary>
    [AutomaticRetry(Attempts = 0)]
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await _runner.RunClaimedAsync(cancellationToken);
        await SendSummaryAsync();
    }

    /// <summary>
    /// Tells the shop owner how the run went (the same inbox as the new-order emails). Mail trouble never fails the job:
    /// the run is already recorded.
    /// </summary>
    private async Task SendSummaryAsync()
    {
        if (!_owner.IsEnabled || !_email.IsConfigured)
        {
            return;
        }

        try
        {
            if ((await _schedule.GetAsync()).LastRun is not { } run)
            {
                return;
            }

            var outcome = run.Interrupted ? "stopped early" : "finished";
            var without = run.Done - run.Found;
            var subject = string.Create(
                CultureInfo.InvariantCulture, $"Price check {outcome}: {run.Found} of {run.Total} prices found");
            var text = string.Create(
                CultureInfo.InvariantCulture,
                $"The automatic price check {outcome}.\n\nPages read: {run.Done} of {run.Total}\nPrices found: {run.Found}\nWithout a price: {without}\n\nOpen the Scraper tab to review and apply the new prices.");
            var html = string.Create(
                CultureInfo.InvariantCulture,
                $"<p>The automatic price check <strong>{outcome}</strong>.</p><ul><li>Pages read: {run.Done} of {run.Total}</li><li>Prices found: {run.Found}</li><li>Without a price: {without}</li></ul><p>Open the Scraper tab to review and apply the new prices.</p>");

            await _email.SendAsync(new EmailMessage(_owner.ToAddress!.Trim(), "Dr Cosmetics", subject, html, text));
        }
        catch
        {
            // The summary is a courtesy; the run itself is already recorded.
        }
    }
}
