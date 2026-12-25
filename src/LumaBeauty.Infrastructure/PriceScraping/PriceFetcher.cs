using System.Diagnostics;
using LumaBeauty.Application.Administration;
using Microsoft.Extensions.Logging;

namespace LumaBeauty.Infrastructure.PriceScraping;

/// <summary>
/// Reads the price of a competitor's page by trying the ways of getting it in order: a plain request first (fast, and
/// the least that can go wrong), then a real browser when the plain answer held no price (a shop that serves prices only
/// to browsers, or builds its pages with scripts). A failure that no other way could fix (a forbidden address, a page
/// that does not exist, a shop that cannot be reached) ends the search at once.
/// </summary>
public sealed class PriceFetcher : IPriceFetcher
{
    private readonly IReadOnlyList<IPageSource> _sources;
    private readonly ILogger<PriceFetcher> _logger;

    public PriceFetcher(IEnumerable<IPageSource> sources, ILogger<PriceFetcher> logger)
    {
        _sources = sources.Where(source => source.IsAvailable).ToList();
        _logger = logger;
    }

    public async Task<PriceFetchResult> FetchAsync(Uri url, CancellationToken cancellationToken = default)
    {
        var outcome = PriceFetchStatus.Failed;

        foreach (var source in _sources)
        {
            if (!source.CanHandle(url))
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();

            var started = Stopwatch.GetTimestamp();
            var status = PriceFetchStatus.Failed;
            PriceFetchedReading? reading = null;

            try
            {
                var page = await source.GetAsync(url, cancellationToken);

                if (page.Status != PageStatus.Ok)
                {
                    status = Map(page.Status);
                }
                else if ((source.Engine.Equals("shopify", StringComparison.OrdinalIgnoreCase)
                    ? ShopifyProductParser.Parse(page.Html ?? string.Empty)
                    : PricePageParser.Parse(page.Html ?? string.Empty, url)) is { } parsed)
                {
                    status = PriceFetchStatus.Found;
                    reading = new PriceFetchedReading(parsed.Price, parsed.Currency, parsed.Strategy, source.Engine, parsed.Title);
                }
                else
                {
                    status = PriceFetchStatus.NoPrice;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // A source promises not to throw; a bug in one must not take the whole check down with it.
                _logger.LogError(exception, "The {Engine} page source threw for host {Host}.", source.Engine, url.Host);
            }

            // Only the host is logged: a full address can carry a session or tracking token.
            _logger.LogInformation(
                "Price check of host {Host} with {Engine}: {Status} in {Elapsed} ms.",
                url.Host,
                source.Engine,
                status,
                (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);

            if (reading is not null)
            {
                return PriceFetchResult.Found(reading);
            }

            // A later way that merely failed to start says less than the earlier answer ("the shop refused").
            if (status != PriceFetchStatus.Failed || outcome == PriceFetchStatus.Failed)
            {
                outcome = status;
            }

            if (!AnotherWayMayHelp(status))
            {
                break;
            }
        }

        return PriceFetchResult.Failed(outcome);
    }

    private static PriceFetchStatus Map(PageStatus status) => status switch
    {
        PageStatus.Blocked => PriceFetchStatus.Blocked,
        PageStatus.Refused => PriceFetchStatus.Refused,
        PageStatus.NotFound => PriceFetchStatus.NotFound,
        PageStatus.Unreachable => PriceFetchStatus.Unreachable,
        PageStatus.TimedOut => PriceFetchStatus.TimedOut,
        PageStatus.TooLarge => PriceFetchStatus.TooLarge,
        PageStatus.NotAPage => PriceFetchStatus.NotAPage,
        _ => PriceFetchStatus.Failed
    };

    /// <summary>Whether a browser could still get what a plain request could not.</summary>
    private static bool AnotherWayMayHelp(PriceFetchStatus status) =>
        status is PriceFetchStatus.NoPrice
            or PriceFetchStatus.Refused
            or PriceFetchStatus.TimedOut
            or PriceFetchStatus.Failed;
}
