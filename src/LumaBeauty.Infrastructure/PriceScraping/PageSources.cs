using System.Net;
using LumaBeauty.Application.Common;
using Microsoft.Extensions.Configuration;

namespace LumaBeauty.Infrastructure.PriceScraping;

/// <summary>How getting the HTML of a page ended.</summary>
public enum PageStatus
{
    Ok,

    /// <summary>The address (or a redirect, or something the page loads) points into a private or internal network.</summary>
    Blocked,

    /// <summary>The shop turned the request away: 401, 403, 429, 451, 503 or a bot-protection answer.</summary>
    Refused,

    NotFound,

    /// <summary>The name does not resolve, the connection was refused or dropped, or the certificate is not valid.</summary>
    Unreachable,

    TimedOut,
    TooLarge,

    /// <summary>The answer is not a web page (an image, a download, JSON).</summary>
    NotAPage,

    /// <summary>Anything else: too many redirects, a server error, an unexpected failure.</summary>
    Failed
}

/// <summary>The HTML of a page, or why there is none.</summary>
public sealed record PageResult(PageStatus Status, string? Html = null)
{
    public static PageResult Ok(string html) => new(PageStatus.Ok, html);

    public static PageResult Failure(PageStatus status) => new(status);
}

/// <summary>
/// One way of getting the HTML of a product page: a plain request, or a real browser that also runs the page's scripts
/// (some shops only show a price, or only answer, to a browser).
/// </summary>
public interface IPageSource
{
    /// <summary><c>http</c> or <c>browser</c>; stored with every reading.</summary>
    string Engine { get; }

    /// <summary>False when this way cannot be used on this machine (a browser that is switched off or not installed).</summary>
    bool IsAvailable { get; }

    /// <summary>
    /// Gets the page. Never throws for a page that cannot be read (the status says why); only a cancellation requested
    /// by the caller surfaces as <see cref="OperationCanceledException"/>.
    /// </summary>
    Task<PageResult> GetAsync(Uri url, CancellationToken cancellationToken);
}

/// <summary>Which network addresses and ports the scraper may connect to.</summary>
public interface IAddressPolicy
{
    bool IsAllowed(IPAddress address);

    /// <summary>
    /// Whether a plain request may go to this port. A shop's product page is on the web's own ports; allowing any port
    /// would let an address typed here probe other services on a public host.
    /// </summary>
    bool IsAllowedPort(int port) => true;
}

/// <summary>The policy the application runs with: public internet addresses only, on the web's own ports.</summary>
public sealed class PublicAddressPolicy : IAddressPolicy
{
    public bool IsAllowed(IPAddress address) => PublicAddress.IsPublic(address);

    public bool IsAllowedPort(int port) => port is 80 or 443;
}

/// <summary>The <c>Scraper</c> configuration section, with every value held to a sane range.</summary>
public sealed class ScraperOptions
{
    public string UserAgent { get; init; } = "LumaBeautyPriceCheck/1.0 (price comparison for this shop)";

    /// <summary>Time allowed for a plain request, redirects included.</summary>
    public int TimeoutSeconds { get; init; } = 20;

    /// <summary>The largest page (after decompression) that is read; a bigger one is refused.</summary>
    public int MaxPageKilobytes { get; init; } = 4096;

    public BrowserScraperOptions Browser { get; init; } = new();

    /// <summary>The automatic daily check. When it runs is set by an administrator and kept in the database.</summary>
    public ScraperScheduleOptions Schedule { get; init; } = new();

    public TimeSpan Timeout => TimeSpan.FromSeconds(Math.Clamp(TimeoutSeconds, 5, 120));

    public int MaxPageBytes => Math.Clamp(MaxPageKilobytes, 256, 16_384) * 1024;

    public string EffectiveUserAgent => string.IsNullOrWhiteSpace(UserAgent)
        ? new ScraperOptions().UserAgent
        : UserAgent.Trim();

    public static ScraperOptions Load(IConfiguration configuration) =>
        configuration.GetSection("Scraper").Get<ScraperOptions>() ?? new ScraperOptions();
}

public sealed class ScraperScheduleOptions
{
    /// <summary>Whether this host carries out the automatic check at all. Off in tests, which call the runner directly.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>
    /// The wait between two pages of one run, so another shop sees one visitor at a time (the "check all" button waits a
    /// second as well).
    /// </summary>
    public int PauseMilliseconds { get; init; } = 1000;

    public TimeSpan Pause => TimeSpan.FromMilliseconds(Math.Clamp(PauseMilliseconds, 0, 60_000));
}

public sealed class BrowserScraperOptions
{
    /// <summary>Whether a real browser may be used when a plain request does not find a price.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Path of a Chrome or Edge executable; empty looks for an installed one.</summary>
    public string? ExecutablePath { get; init; }

    /// <summary>Time allowed for one page in the browser, start-up included.</summary>
    public int TimeoutSeconds { get; init; } = 45;

    /// <summary>
    /// Starts the browser without its sandbox. Only for a host where it cannot start otherwise (some service accounts);
    /// the pages it opens are untrusted, so the default is off.
    /// </summary>
    public bool NoSandbox { get; init; }

    /// <summary>
    /// The user agent the browser sends. Empty: the installed browser's own, without the "Headless" marker that headless
    /// Chrome adds and that many shops refuse.
    /// </summary>
    public string? UserAgent { get; init; }

    public TimeSpan Timeout => TimeSpan.FromSeconds(Math.Clamp(TimeoutSeconds, 10, 180));
}
