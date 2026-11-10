using System.Collections.Concurrent;
using LumaBeauty.Application.Administration;

namespace LumaBeauty.IntegrationTests.Infrastructure;

/// <summary>
/// Stands in for the network of the price scraper: pages of "other shops" are scripted by address and nothing is ever
/// fetched. An address nobody scripted answers like a shop that cannot be reached.
/// </summary>
public sealed class FakePriceFetcher : IPriceFetcher
{
    private readonly ConcurrentDictionary<string, Func<CancellationToken, Task<PriceFetchResult>>> _pages =
        new(StringComparer.Ordinal);

    private readonly ConcurrentQueue<string> _requests = new();

    /// <summary>Every address that was asked for, in order.</summary>
    public IReadOnlyList<string> Requests => _requests.ToArray();

    /// <summary>The page shows this price.</summary>
    public void Page(
        string url,
        decimal price,
        string? currency = "EGP",
        string strategy = "json-ld",
        string engine = "http",
        string? title = "Test product")
    {
        var found = PriceFetchResult.Found(new PriceFetchedReading(price, currency, strategy, engine, title));
        _pages[Key(url)] = _ => Task.FromResult(found);
    }

    /// <summary>Reading the page ends this way.</summary>
    public void Fails(string url, PriceFetchStatus status) =>
        _pages[Key(url)] = _ => Task.FromResult(PriceFetchResult.Failed(status));

    /// <summary>Something happens while the page is being read (another administrator moves the link), then it shows the price.</summary>
    public void During(string url, Func<Task> meanwhile, decimal price)
    {
        var found = PriceFetchResult.Found(new PriceFetchedReading(price, "EGP", "json-ld", "http", "Test product"));
        _pages[Key(url)] = async _ =>
        {
            await meanwhile();
            return found;
        };
    }

    /// <summary>The page never answers until the caller gives up.</summary>
    public void Hangs(string url) =>
        _pages[Key(url)] = async cancellationToken =>
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return PriceFetchResult.Failed(PriceFetchStatus.TimedOut);
        };

    public async Task<PriceFetchResult> FetchAsync(Uri url, CancellationToken cancellationToken = default)
    {
        _requests.Enqueue(url.AbsoluteUri);

        return _pages.TryGetValue(url.AbsoluteUri, out var page)
            ? await page(cancellationToken)
            : PriceFetchResult.Failed(PriceFetchStatus.Unreachable);
    }

    /// <summary>A shop address as the application stores it, for a test to script and to look up.</summary>
    public static string Key(string url) => new Uri(url).AbsoluteUri;
}
