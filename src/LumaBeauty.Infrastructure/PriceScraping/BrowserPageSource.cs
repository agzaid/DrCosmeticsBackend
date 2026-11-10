using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using PuppeteerSharp;

namespace LumaBeauty.Infrastructure.PriceScraping;

/// <summary>
/// Gets a page with the machine's own headless Chrome or Edge, so that shops which answer plain clients with an empty
/// page, or which put the price into the DOM with JavaScript, can still be read. The page is untrusted and the address
/// was typed by an administrator, so every request the browser makes is vetted before it leaves (see
/// <see cref="RequestGuard"/>): a hostile page must not be able to make this server talk to its own network.
/// </summary>
/// <remarks>
/// A browser is started per call and gone before the call returns; nothing long-lived exists to leak memory, cookies or a
/// compromised renderer from one reading to the next. Only one runs at a time, because a browser is heavy and the
/// callers are administrators clicking buttons, not a crawl.
/// </remarks>
public sealed class BrowserPageSource : IPageSource, IAsyncDisposable
{
    /// <summary>
    /// What a price looks like once a page has rendered it: structured data, the Open Graph / schema.org price tags, or
    /// the Amazon price-to-pay block. The same set the parser reads, so waiting stops as soon as there is anything to parse.
    /// </summary>
    private const string PriceProbe =
        "() => document.querySelector('script[type=\"application/ld+json\"], meta[property=\"product:price:amount\"], "
        + "meta[property=\"og:price:amount\"], [itemprop=\"price\"], .priceToPay') !== null";

    /// <summary>
    /// Removes the browser APIs that open connections outside request interception. Not configurable, so the page cannot
    /// put them back.
    /// </summary>
    private const string DisableNetworkApis =
        "() => { for (const name of ['WebSocket', 'WebSocketStream', 'WebTransport', 'Worker', 'SharedWorker', "
        + "'RTCPeerConnection', 'webkitRTCPeerConnection']) { try { Object.defineProperty(window, name, "
        + "{ value: undefined, writable: false, configurable: false }); } catch (e) {} } }";

    /// <summary>How long a page's scripts get to put a price into the DOM after it has loaded.</summary>
    private static readonly TimeSpan PriceWait = TimeSpan.FromSeconds(6);

    /// <summary>Room kept at the end of the budget to read the DOM after waiting for a price.</summary>
    private static readonly TimeSpan ReadReserve = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan CloseGrace = TimeSpan.FromSeconds(3);

    private readonly ScraperOptions _options;
    private readonly IAddressPolicy _policy;
    private readonly ILogger<BrowserPageSource> _logger;
    private readonly string? _executablePath;
    private readonly SemaphoreSlim _turn = new(1, 1);

    public BrowserPageSource(ScraperOptions options, IAddressPolicy policy, ILogger<BrowserPageSource> logger)
    {
        _options = options;
        _policy = policy;
        _logger = logger;
        _executablePath = options.Browser.Enabled ? BrowserLocator.Find(options.Browser.ExecutablePath) : null;
        IsAvailable = _executablePath is not null;

        // Without this line a host with no Chrome or Edge would only ever show "no price was found" for the shops that need one.
        if (options.Browser.Enabled && !IsAvailable)
        {
            _logger.LogWarning(
                "Price scraper: no Chrome or Edge was found (configured path: '{ConfiguredPath}'), so pages are read with plain "
                + "requests only. Install one, set Scraper:Browser:ExecutablePath, or set Scraper:Browser:Enabled to false to stop "
                + "this warning.",
                options.Browser.ExecutablePath ?? string.Empty);
        }
    }

    public string Engine => "browser";

    public bool IsAvailable { get; }

    public async Task<PageResult> GetAsync(Uri url, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(url);

        if (!IsAvailable)
        {
            return PageResult.Failure(PageStatus.Failed);
        }

        await _turn.WaitAsync(cancellationToken);
        try
        {
            return await ReadAsync(url, cancellationToken);
        }
        finally
        {
            _turn.Release();
        }
    }

    public ValueTask DisposeAsync()
    {
        _turn.Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task<PageResult> ReadAsync(Uri url, CancellationToken cancellationToken)
    {
        // The budget starts now, when this call's turn starts, not when it was queued behind another one.
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(_options.Browser.Timeout);
        var clock = Stopwatch.StartNew();

        var userDataDir = Path.Combine(Path.GetTempPath(), "luma-price-scraper", Guid.NewGuid().ToString("N"));
        Task<IBrowser>? launch = null;
        Task<PageResult>? work = null;
        IBrowser? browser = null;

        try
        {
            Directory.CreateDirectory(userDataDir);
            launch = Puppeteer.LaunchAsync(BuildLaunchOptions(userDataDir, _options.Browser.Timeout - clock.Elapsed));

            try
            {
                browser = await launch.WaitAsync(budget.Token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(
                    ex,
                    "The browser at {Executable} could not be started. Set Scraper:Browser:ExecutablePath to a working Chrome or "
                    + "Edge, or Scraper:Browser:NoSandbox to true when its sandbox cannot start on this host.",
                    _executablePath);
                return PageResult.Failure(PageStatus.Failed);
            }

            // Puppeteer calls take no token; the budget is enforced around the whole piece of work instead, and the
            // browser is killed afterwards, which ends whatever the abandoned calls were waiting for.
            work = LoadAsync(browser, url, clock, budget.Token);
            return await work.WaitAsync(budget.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return PageResult.Failure(PageStatus.TimedOut);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Reading {Host} with the browser failed unexpectedly.", url.Host);
            return PageResult.Failure(PageStatus.Failed);
        }
        finally
        {
            await ShutDownAsync(browser, launch, work);
            await DeleteDirectoryAsync(userDataDir);
        }
    }

    private LaunchOptions BuildLaunchOptions(string userDataDir, TimeSpan remaining)
    {
        var args = new List<string>
        {
            "--disable-extensions",
            "--disable-sync",
            "--disable-background-networking",
            "--disable-component-update",
            "--no-first-run",
            "--no-default-browser-check",
            "--mute-audio",
            "--disable-gpu",
            "--blink-settings=imagesEnabled=false",

            // A page's window.open would create a window no request interception is attached to.
            "--block-new-web-contents",
            // WebRTC could otherwise probe the local network over UDP, which interception cannot see.
            "--force-webrtc-ip-handling-policy=disable_non_proxied_udp"
        };

        if (_options.Browser.NoSandbox)
        {
            args.Add("--no-sandbox");
        }

        var milliseconds = (int)Math.Max(1000, remaining.TotalMilliseconds);
        return new LaunchOptions
        {
            Headless = true,
            ExecutablePath = _executablePath,
            UserDataDir = userDataDir,
            Args = [.. args],
            Timeout = milliseconds,
            ProtocolTimeout = milliseconds,
            // Puppeteer's defaults switch the popup blocker off, which would let a page open the window described above.
            IgnoredDefaultArgs = ["--disable-popup-blocking"]
        };
    }

    /// <summary>The configured user agent, else the browser's own without the "Headless" marker.</summary>
    private string UserAgentFor(string browserUserAgent) =>
        string.IsNullOrWhiteSpace(_options.Browser.UserAgent)
            ? browserUserAgent.Replace("HeadlessChrome", "Chrome", StringComparison.Ordinal)
            : _options.Browser.UserAgent.Trim();

    private async Task<PageResult> LoadAsync(IBrowser browser, Uri url, Stopwatch clock, CancellationToken token)
    {
        var context = await browser.CreateBrowserContextAsync(new BrowserContextOptions
        {
            DownloadBehavior = new DownloadBehavior { Policy = DownloadPolicy.Deny }
        });
        var page = await context.NewPageAsync();

        // Headless Chrome announces itself in its user agent, and shops that turn automation away answer that with a
        // protocol error before any page is sent (Carrefour does). It is the browser's one marker removed here: the
        // browser is still an automated browser, it solves no challenge, and a shop that refuses it is reported as such.
        await page.SetUserAgentAsync(UserAgentFor(await browser.GetUserAgentAsync()));

        var guard = new RequestGuard(_policy, _logger, token);

        // Request interception never sees web socket handshakes (a GET with side effects), nor what a worker or WebRTC
        // does, so a page does not get those APIs; a price never needs them. Injected into every frame before its own
        // scripts, so a frame the page creates cannot hand out the originals either.
        await page.EvaluateFunctionOnNewDocumentAsync(DisableNetworkApis);

        // The handler is attached before interception is switched on: a request paused with nobody to resolve it hangs.
        page.Request += guard.OnRequest;
        page.Dialog += guard.OnDialog;
        await page.SetRequestInterceptionAsync(true);
        await page.SetBypassServiceWorkerAsync(true);

        IResponse? response;
        try
        {
            response = await page.GoToAsync(url.AbsoluteUri, new NavigationOptions
            {
                WaitUntil = [WaitUntilNavigation.DOMContentLoaded],
                Timeout = (int)Math.Max(1000, (_options.Browser.Timeout - clock.Elapsed).TotalMilliseconds)
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return MapNavigationFailure(guard, ex, url);
        }

        guard.MainDocumentLoaded();

        if (guard.MainDocumentRefused)
        {
            return PageResult.Failure(PageStatus.Blocked);
        }

        if (response is null)
        {
            return PageResult.Failure(PageStatus.Failed);
        }

        // The name was checked before the request went out, but the browser resolves it again itself; a hostile DNS
        // server could answer differently the second time. The address that really answered is the last word.
        if (!guard.AnsweredByAllowedAddress(response))
        {
            _logger.LogWarning("The page at {Host} was answered from an address the policy does not allow.", url.Host);
            return PageResult.Failure(PageStatus.Blocked);
        }

        var byStatus = MapStatus((int)response.Status);
        if (byStatus is not null)
        {
            return PageResult.Failure(byStatus.Value);
        }

        if (!IsHtml(response))
        {
            return PageResult.Failure(PageStatus.NotAPage);
        }

        await WaitForPriceAsync(page, _options.Browser.Timeout - clock.Elapsed);

        var html = await ReadContentAsync(page);
        return html.Length > _options.MaxPageBytes
            ? PageResult.Failure(PageStatus.TooLarge)
            : PageResult.Ok(html);
    }

    private async Task WaitForPriceAsync(IPage page, TimeSpan remaining)
    {
        var wait = Min(PriceWait, remaining - ReadReserve);
        var waited = Stopwatch.StartNew();

        while (waited.Elapsed < wait)
        {
            try
            {
                await page.WaitForFunctionAsync(PriceProbe, new WaitForFunctionOptions
                {
                    Timeout = (int)Math.Max(100, (wait - waited.Elapsed).TotalMilliseconds),
                    PollingInterval = 100
                });
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException && IsNavigationRace(ex))
            {
                // The page navigated itself under the probe (a locale or tracking redirect): look again on the page
                // that replaced it, for as long as the wait lasts.
                await Task.Delay(300);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // No price appeared in time: the page is still read, the parser decides.
                _logger.LogDebug("No price element appeared in the rendered page: {Reason}", ex.GetType().Name);
                return;
            }
        }
    }

    /// <summary>
    /// The rendered document. A page that navigates itself just before the read destroys the document under it, so the
    /// read is repeated on the page that replaced it (a few times; a page that never settles is a failure).
    /// </summary>
    private async Task<string> ReadContentAsync(IPage page)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await page.GetContentAsync();
            }
            catch (Exception ex) when (attempt < 4 && ex is not OperationCanceledException && IsNavigationRace(ex))
            {
                _logger.LogDebug("The page navigated while it was being read; reading again (attempt {Attempt}).", attempt);
                await Task.Delay(400);
            }
        }
    }

    private static bool IsNavigationRace(Exception ex) =>
        ex.Message.Contains("Execution context was destroyed", StringComparison.Ordinal)
        || ex.Message.Contains("Cannot find context with specified id", StringComparison.Ordinal);

    private PageResult MapNavigationFailure(RequestGuard guard, Exception ex, Uri url)
    {
        if (guard.MainDocumentRefused)
        {
            return PageResult.Failure(PageStatus.Blocked);
        }

        if (ex is TimeoutException)
        {
            return PageResult.Failure(PageStatus.TimedOut);
        }

        var message = ex.Message;

        // Aborted by the browser itself: the answer was a download (denied), not a page.
        if (message.Contains("net::ERR_ABORTED", StringComparison.Ordinal))
        {
            return PageResult.Failure(PageStatus.NotAPage);
        }

        if (message.Contains("net::ERR_NAME_NOT_RESOLVED", StringComparison.Ordinal)
            || message.Contains("net::ERR_CONNECTION_", StringComparison.Ordinal)
            || message.Contains("net::ERR_CERT_", StringComparison.Ordinal)
            || message.Contains("net::ERR_SSL_", StringComparison.Ordinal)
            || message.Contains("net::ERR_ADDRESS_UNREACHABLE", StringComparison.Ordinal)
            || message.Contains("net::ERR_INTERNET_DISCONNECTED", StringComparison.Ordinal)
            || message.Contains("net::ERR_TIMED_OUT", StringComparison.Ordinal))
        {
            return PageResult.Failure(PageStatus.Unreachable);
        }

        _logger.LogWarning("Navigating to {Host} with the browser failed: {Reason}", url.Host, FirstLine(message));
        return PageResult.Failure(PageStatus.Failed);
    }

    private static PageStatus? MapStatus(int status) => status switch
    {
        404 or 410 => PageStatus.NotFound,
        401 or 403 or 429 or 451 or 503 => PageStatus.Refused,
        >= 400 => PageStatus.Failed,
        _ => null
    };

    private static bool IsHtml(IResponse response)
    {
        foreach (var (name, value) in response.Headers)
        {
            if (!string.Equals(name, "content-type", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var mediaType = value.Split(';', 2)[0].Trim();
            return string.Equals(mediaType, "text/html", StringComparison.OrdinalIgnoreCase)
                || string.Equals(mediaType, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase);
        }

        // No declared type: the browser sniffed it and rendered a document, so it is one.
        return true;
    }

    /// <summary>
    /// Ends the browser: politely first, then by force with its whole process tree, because a renderer busy in a hostile
    /// script ignores a polite request. Runs in <c>finally</c> and so must not throw.
    /// </summary>
    private async Task ShutDownAsync(IBrowser? browser, Task<IBrowser>? launch, Task? work)
    {
        if (browser is null && launch is not null)
        {
            // A launch we stopped waiting for may still deliver a running browser; it must not be left behind.
            try
            {
                browser = await launch.WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (Exception)
            {
                // Failed or still pending; Puppeteer kills the process of a launch that fails.
            }
        }

        if (browser is not null)
        {
            Process? process = null;
            try
            {
                process = browser.Process;
            }
            catch (Exception)
            {
                // Nothing to kill by hand.
            }

            try
            {
                await browser.CloseAsync().WaitAsync(CloseGrace);
            }
            catch (Exception)
            {
                // Closing gracefully is a courtesy; the kill below is the guarantee.
            }

            try
            {
                if (process is { HasExited: false })
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync().WaitAsync(CloseGrace);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "The browser process could not be stopped.");
            }
        }

        if (work is not null)
        {
            // Calls abandoned on a timeout or cancellation fail now that the browser is gone; observe them.
            try
            {
                await work.WaitAsync(CloseGrace);
            }
            catch (Exception)
            {
                // Already reported or irrelevant.
            }
        }
    }

    private async Task DeleteDirectoryAsync(string path)
    {
        // Chrome's child processes can hold files for a moment after the main process is gone.
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive: true);
                }

                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 5)
                {
                    _logger.LogWarning("The temporary browser profile {Path} could not be deleted: {Reason}", path, ex.Message);
                    return;
                }

                await Task.Delay(200);
            }
        }
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    private static string FirstLine(string text)
    {
        var end = text.IndexOfAny(['\r', '\n']);
        return end < 0 ? text : text[..end];
    }

    /// <summary>
    /// Decides, for one call, whether each request the browser wants to make may be sent. Allowed: http and https to a
    /// host whose addresses ALL pass the <see cref="IAddressPolicy"/>, for a main-frame document, a script, XHR or fetch;
    /// plus the non-network data:, blob: and about:. Everything else (images, styles, fonts, media, sub-frame documents,
    /// web sockets, pings...) is aborted: it is not needed to read a price, and each one is a chance to reach somewhere
    /// the page must not.
    /// </summary>
    private sealed class RequestGuard
    {
        private enum Verdict
        {
            Allowed,
            Forbidden,
            Unresolvable
        }

        private readonly IAddressPolicy _policy;
        private readonly ILogger _logger;
        private readonly CancellationToken _token;
        private readonly ConcurrentDictionary<string, Lazy<Task<Verdict>>> _hosts = new(StringComparer.OrdinalIgnoreCase);
        private volatile bool _mainDocumentRefused;
        private volatile bool _mainDocumentLoaded;

        public RequestGuard(IAddressPolicy policy, ILogger logger, CancellationToken token)
        {
            _policy = policy;
            _logger = logger;
            _token = token;
        }

        /// <summary>True when the initial address or a redirect of it was refused: the page itself is out of bounds.</summary>
        public bool MainDocumentRefused => _mainDocumentRefused;

        /// <summary>
        /// From here on a refused main-frame navigation is just a script wandering off: it is aborted like any refused
        /// request, but the page that did load is still the answer.
        /// </summary>
        public void MainDocumentLoaded() => _mainDocumentLoaded = true;

        public bool AnsweredByAllowedAddress(IResponse response)
        {
            var text = response.RemoteAddress?.IP?.Trim('[', ']');
            if (string.IsNullOrEmpty(text))
            {
                return true;
            }

            return IPAddress.TryParse(text, out var address) && _policy.IsAllowed(address);
        }

        /// <summary>
        /// A handler of a Puppeteer event, so it cannot return a task; it must never throw, and it resolves the request
        /// exactly once: continued when allowed, aborted otherwise (an error while deciding counts as "not allowed").
        /// </summary>
        public async void OnRequest(object? sender, RequestEventArgs e)
        {
            var request = e.Request;
            var abortWith = RequestAbortErrorCode.BlockedByClient;
            var allowed = false;

            try
            {
                var verdict = await JudgeAsync(request);
                allowed = verdict == Verdict.Allowed;
                if (verdict == Verdict.Unresolvable)
                {
                    // The browser reports the same error it would have met itself, so a mistyped host is "unreachable".
                    abortWith = RequestAbortErrorCode.NameNotResolved;
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Judging a browser request failed; it is refused.");
            }

            try
            {
                if (allowed)
                {
                    await request.ContinueAsync();
                }
                else
                {
                    await request.AbortAsync(abortWith);
                }
            }
            catch (Exception ex)
            {
                // The page may be closing, or the request was resolved by the browser meanwhile; nothing left to do.
                _logger.LogDebug(ex, "Resolving a browser request failed.");
            }
        }

        /// <summary>A page that opens an alert or a confirm would wait for a person who is not there.</summary>
        public async void OnDialog(object? sender, DialogEventArgs e)
        {
            try
            {
                await e.Dialog.Dismiss();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Dismissing a page dialog failed.");
            }
        }

        private async Task<Verdict> JudgeAsync(IRequest request)
        {
            var isDocument = request.ResourceType == ResourceType.Document;
            var isMainFrame = request.Frame is { ParentFrame: null };

            switch (request.ResourceType)
            {
                case ResourceType.Document when isMainFrame:
                case ResourceType.Script:
                case ResourceType.Xhr:
                case ResourceType.Fetch:
                    break;
                default:
                    _logger.LogDebug("Browser request of type {Type} refused.", request.ResourceType);
                    return Verdict.Forbidden;
            }

            var verdict = await JudgeAddressAsync(request.Url);

            // A page that is itself refused is Blocked, but only while it is being loaded.
            if (verdict == Verdict.Forbidden && isDocument && isMainFrame && !_mainDocumentLoaded)
            {
                _mainDocumentRefused = true;
            }

            return verdict;
        }

        private async Task<Verdict> JudgeAddressAsync(string address)
        {
            if (!Uri.TryCreate(address, UriKind.Absolute, out var uri))
            {
                return Verdict.Forbidden;
            }

            if (uri.Scheme is "data" or "blob" or "about")
            {
                return Verdict.Allowed;
            }

            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            {
                _logger.LogWarning("Browser request with scheme {Scheme} refused.", uri.Scheme);
                return Verdict.Forbidden;
            }

            var host = uri.DnsSafeHost;

            // One lookup per host per call, however many requests the page makes to it.
            var verdict = await _hosts.GetOrAdd(host, h => new Lazy<Task<Verdict>>(() => ResolveAsync(h))).Value;
            if (verdict == Verdict.Forbidden)
            {
                _logger.LogWarning("Browser request to {Host} refused: the address is not allowed.", host);
            }

            return verdict;
        }

        private async Task<Verdict> ResolveAsync(string host)
        {
            if (IPAddress.TryParse(host, out var literal))
            {
                return _policy.IsAllowed(literal) ? Verdict.Allowed : Verdict.Forbidden;
            }

            IPAddress[] addresses;
            try
            {
                addresses = await Dns.GetHostAddressesAsync(host, _token);
            }
            catch (SocketException)
            {
                return Verdict.Unresolvable;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return Verdict.Forbidden;
            }

            if (addresses.Length == 0)
            {
                return Verdict.Unresolvable;
            }

            // One internal address among the public ones is enough to refuse: the browser may pick any of them.
            foreach (var address in addresses)
            {
                if (!_policy.IsAllowed(address))
                {
                    return Verdict.Forbidden;
                }
            }

            return Verdict.Allowed;
        }
    }
}
