using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Competitors.Commands.ScrapeCompetitorPrice;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LumaBeauty.Infrastructure.PriceScraping;

/// <summary>
/// Carries out the automatic price check: when the schedule is due, reads every linked page one after the other with the
/// same use case the "check all" button calls, and records how the run went on the schedule. A run only reads pages; it
/// never applies a price. The timing lives in <see cref="ScrapeScheduleService"/>, so a test can call this directly.
/// </summary>
public sealed class ScheduledScrapeRunner
{
    /// <summary>The end of a run is written even when the host is stopping; this bounds how long that may take.</summary>
    private static readonly TimeSpan FinishTimeout = TimeSpan.FromSeconds(10);

    private readonly IServiceScopeFactory _scopes;
    private readonly ScraperScheduleOptions _options;
    private readonly IClock _clock;
    private readonly ILogger<ScheduledScrapeRunner> _logger;

    public ScheduledScrapeRunner(
        IServiceScopeFactory scopes,
        ScraperOptions options,
        IClock clock,
        ILogger<ScheduledScrapeRunner> logger)
    {
        _scopes = scopes;
        _options = options.Schedule;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>
    /// Starts and carries out the run the schedule is due for at <paramref name="nowUtc"/>, and answers when it has
    /// ended. False, having done nothing, when no run is due or another run has taken the moment.
    /// </summary>
    public async Task<bool> RunIfDueAsync(DateTime nowUtc, CancellationToken cancellationToken)
    {
        await using (var scope = _scopes.CreateAsyncScope())
        {
            var schedule = scope.ServiceProvider.GetRequiredService<IScraperScheduleStore>();
            var state = await schedule.GetAsync(cancellationToken);

            if (ScraperScheduleRules.DueRunUtc(state, nowUtc, StoreTimeZone.Zone) is not { } due
                || !await schedule.TryStartRunAsync(due, nowUtc, cancellationToken))
            {
                return false;
            }
        }

        _logger.LogInformation("Automatic price check started.");
        await ReadLinkedPagesAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// A run that was going when an earlier host stopped can never report its end; this closes it. Called once when a
    /// host starts, when nothing of this host can be running.
    /// </summary>
    public async Task AbandonUnfinishedRunAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var schedule = scope.ServiceProvider.GetRequiredService<IScraperScheduleStore>();

        if (await schedule.TryAbandonUnfinishedRunAsync(_clock.UtcNow, cancellationToken))
        {
            _logger.LogWarning("An automatic price check that was going when the host stopped was closed as interrupted.");
        }
    }

    private async Task ReadLinkedPagesAsync(CancellationToken cancellationToken)
    {
        var total = 0;
        var done = 0;
        var found = 0;
        var interrupted = false;

        try
        {
            var targets = await InScopeAsync(
                scope => scope.ServiceProvider.GetRequiredService<ICompetitorReadQueries>()
                    .GetTargetsAsync(CompetitorPriceRules.MaxTargets, cancellationToken));

            total = targets.Count;
            await ReportAsync(total, done, found, cancellationToken);

            foreach (var target in targets)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (await ReadPageAsync(target, cancellationToken))
                {
                    found++;
                }

                done++;
                await ReportAsync(total, done, found, cancellationToken);

                // The shops are other people's servers: one page at a time, with a pause in between.
                if (done < total && _options.Pause > TimeSpan.Zero)
                {
                    await Task.Delay(_options.Pause, cancellationToken);
                }
            }
        }
        catch (OperationCanceledException)
        {
            interrupted = true;
            _logger.LogWarning("Automatic price check stopped after {Done} of {Total} pages: the host is stopping.", done, total);
        }
        catch (Exception exception)
        {
            interrupted = true;
            _logger.LogError(exception, "Automatic price check stopped after {Done} of {Total} pages.", done, total);
        }

        await FinishAsync(interrupted);

        if (!interrupted)
        {
            _logger.LogInformation(
                "Automatic price check finished: {Found} of {Total} pages showed a price.", found, total);
        }
    }

    /// <summary>Reads one page. A page that goes wrong is one without a price; it never stops the others.</summary>
    private async Task<bool> ReadPageAsync(CompetitorTargetDto target, CancellationToken cancellationToken)
    {
        try
        {
            var result = await InScopeAsync(
                scope => scope.ServiceProvider.GetRequiredService<IMediator>()
                    .Send(new ScrapeCompetitorPriceCommand(target.VariantId), cancellationToken));

            return result.IsSuccess && result.Value!.Found;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(exception, "Automatic price check of {Variant} failed.", target.Label);
            return false;
        }
    }

    private Task ReportAsync(int total, int done, int found, CancellationToken cancellationToken) =>
        InScopeAsync(scope => scope.ServiceProvider.GetRequiredService<IScraperScheduleStore>()
            .TryReportRunAsync(total, done, found, cancellationToken));

    private async Task FinishAsync(bool interrupted)
    {
        try
        {
            // Not the run's own token: when the host is stopping that one is cancelled, and the end still has to be written.
            using var timeout = new CancellationTokenSource(FinishTimeout);
            await InScopeAsync(scope => scope.ServiceProvider.GetRequiredService<IScraperScheduleStore>()
                .TryFinishRunAsync(_clock.UtcNow, interrupted, timeout.Token));
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "The end of the automatic price check could not be recorded.");
        }
    }

    /// <summary>
    /// Each step gets its own scope, so a long run never holds one database context (and whatever it has tracked) and a
    /// failed step leaves nothing behind for the next.
    /// </summary>
    private async Task<T> InScopeAsync<T>(Func<AsyncServiceScope, Task<T>> work)
    {
        await using var scope = _scopes.CreateAsyncScope();
        return await work(scope);
    }
}

/// <summary>
/// Looks at the schedule twice a minute and has <see cref="ScheduledScrapeRunner"/> carry out the run that is due. A
/// failed look is logged and tried again at the next one. The schedule itself (on or off, which time) is the
/// administrators' to change while the host runs, so it is read from the database each time rather than computed once.
/// </summary>
public sealed class ScrapeScheduleService : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);

    private readonly ScheduledScrapeRunner _runner;
    private readonly ScraperScheduleOptions _options;
    private readonly IClock _clock;
    private readonly ILogger<ScrapeScheduleService> _logger;

    public ScrapeScheduleService(
        ScheduledScrapeRunner runner,
        ScraperOptions options,
        IClock clock,
        ILogger<ScrapeScheduleService> logger)
    {
        _runner = runner;
        _options = options.Schedule;
        _clock = clock;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("The automatic price check is disabled on this host.");
            return;
        }

        try
        {
            // The host is still starting (and applying migrations); the schedule is read once it has settled.
            await Task.Delay(StartupDelay, stoppingToken);
            await TryAsync(() => _runner.AbandonUnfinishedRunAsync(stoppingToken));

            while (!stoppingToken.IsCancellationRequested)
            {
                await TryAsync(() => _runner.RunIfDueAsync(_clock.UtcNow, stoppingToken));
                await Task.Delay(PollInterval, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Host is stopping.
        }
    }

    private async Task TryAsync(Func<Task> step)
    {
        try
        {
            await step();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogError(exception, "The automatic price check could not look at its schedule; it is tried again shortly.");
        }
    }
}
