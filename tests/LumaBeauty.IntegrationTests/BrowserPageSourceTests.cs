using System.Diagnostics;
using System.Net;
using LumaBeauty.Infrastructure.PriceScraping;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace LumaBeauty.IntegrationTests;

/// <summary>A test that needs a real Chrome or Edge; it is skipped (not failed) on a machine that has none.</summary>
public sealed class BrowserFactAttribute : FactAttribute
{
    public BrowserFactAttribute()
    {
        if (BrowserLocator.Find(null) is null)
        {
            Skip = "no Chrome or Edge on this machine";
        }
    }
}

/// <summary>A theory that needs a real Chrome or Edge; skipped on a machine that has none.</summary>
public sealed class BrowserTheoryAttribute : TheoryAttribute
{
    public BrowserTheoryAttribute()
    {
        if (BrowserLocator.Find(null) is null)
        {
            Skip = "no Chrome or Edge on this machine";
        }
    }
}

/// <summary>
/// The real-browser page source against small local servers. 127.0.0.1 plays the shop; 127.0.0.2 (which every desktop OS
/// also routes to this machine) plays the internal network the policy forbids, with a hit counter: a request that
/// reaches it is exactly what the guard exists to prevent.
/// </summary>
[Collection("Browser")]
public sealed class BrowserPageSourceTests
{
    private const string PriceJsonLd =
        """<script type="application/ld+json">{"@type":"Product","offers":{"price":"10"}}</script>""";

    // ---------- availability (no browser needed) ----------

    [Fact]
    public void A_switched_off_browser_is_not_available()
    {
        var options = new ScraperOptions { Browser = new BrowserScraperOptions { Enabled = false } };

        Assert.False(Create(options).IsAvailable);
    }

    [Fact]
    public void A_configured_path_that_does_not_exist_is_not_available_and_does_not_fall_back_to_an_installed_browser()
    {
        var missing = Path.Combine(Path.GetTempPath(), "luma-no-such-dir", "chrome.exe");

        Assert.Null(BrowserLocator.Find(missing));
        Assert.False(Create(new ScraperOptions { Browser = new BrowserScraperOptions { ExecutablePath = missing } }).IsAvailable);
    }

    [Fact]
    public void A_browser_that_is_wanted_but_missing_says_so_in_the_log_and_a_switched_off_one_stays_quiet()
    {
        var missing = Path.Combine(Path.GetTempPath(), "luma-no-such-dir", "chrome.exe");

        var wanted = new ListLogger();
        _ = new BrowserPageSource(
            new ScraperOptions { Browser = new BrowserScraperOptions { ExecutablePath = missing } }, new LoopbackOnlyPolicy(), wanted);

        var switchedOff = new ListLogger();
        _ = new BrowserPageSource(
            new ScraperOptions { Browser = new BrowserScraperOptions { Enabled = false } }, new LoopbackOnlyPolicy(), switchedOff);

        Assert.Contains(wanted.Warnings, w => w.Contains("Scraper:Browser:ExecutablePath") && w.Contains(missing));
        Assert.Empty(switchedOff.Warnings);
    }

    [Fact]
    public async Task A_file_that_is_not_a_browser_ends_as_Failed_with_a_warning_that_names_the_settings()
    {
        var notABrowser = Path.Combine(Path.GetTempPath(), $"luma-not-a-browser-{Guid.NewGuid():N}.exe");
        await File.WriteAllTextAsync(notABrowser, "this is not an executable");
        try
        {
            var logger = new ListLogger();
            await using var source = new BrowserPageSource(
                new ScraperOptions { Browser = new BrowserScraperOptions { ExecutablePath = notABrowser } },
                new LoopbackOnlyPolicy(),
                logger);
            Assert.True(source.IsAvailable);

            var result = await source.GetAsync(new Uri("http://127.0.0.1:1/"), CancellationToken.None);

            Assert.Equal(PageStatus.Failed, result.Status);
            Assert.Contains(logger.Warnings, w => w.Contains("Scraper:Browser:ExecutablePath") && w.Contains("NoSandbox"));
        }
        finally
        {
            File.Delete(notABrowser);
        }
    }

    // ---------- rendering ----------

    [BrowserFact]
    public async Task A_price_a_script_puts_into_the_DOM_after_load_is_in_the_returned_html()
    {
        await using var shop = await LocalServer.StartAsync("127.0.0.1", async ctx =>
        {
            ctx.Response.ContentType = "text/html; charset=utf-8";
            await ctx.Response.WriteAsync(
                """
                <html><body><p>Loading...</p>
                <script>
                setTimeout(function () {
                    var s = document.createElement('span');
                    s.setAttribute('itemprop', 'price');
                    s.setAttribute('content', '99.50');
                    document.body.appendChild(s);
                }, 400);
                </script></body></html>
                """);
        });

        var plain = await new HttpClient().GetStringAsync(shop.Url("/product"));
        await using var source = Create();
        var result = await source.GetAsync(shop.Url("/product"), CancellationToken.None);

        Assert.DoesNotContain("itemprop=\"price\"", plain);
        Assert.Equal(PageStatus.Ok, result.Status);
        Assert.Contains("itemprop=\"price\"", result.Html);
        Assert.Contains("99.50", result.Html);
    }

    [BrowserFact]
    public async Task A_page_that_is_already_complete_is_not_made_to_wait_for_a_price_it_does_not_have()
    {
        await using var shop = await LocalServer.StartAsync("127.0.0.1", async ctx =>
        {
            ctx.Response.ContentType = "text/html";
            await ctx.Response.WriteAsync($"<html><body>{PriceJsonLd}</body></html>");
        });
        await using var source = Create();
        await source.GetAsync(shop.Url("/warm-up"), CancellationToken.None);

        var clock = Stopwatch.StartNew();
        var result = await source.GetAsync(shop.Url("/product"), CancellationToken.None);

        Assert.Equal(PageStatus.Ok, result.Status);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"took {clock.Elapsed}");
    }

    [BrowserFact]
    public async Task The_browser_does_not_announce_itself_as_headless_and_a_configured_user_agent_is_sent_as_it_is()
    {
        // Headless Chrome's own user agent makes some shops (Carrefour) answer with a protocol error before any page.
        string? seen = null;
        await using var shop = await LocalServer.StartAsync("127.0.0.1", async ctx =>
        {
            seen = ctx.Request.Headers.UserAgent.ToString();
            ctx.Response.ContentType = "text/html";
            await ctx.Response.WriteAsync($"<html><body>{PriceJsonLd}</body></html>");
        });

        await using (var own = Create())
        {
            Assert.Equal(PageStatus.Ok, (await own.GetAsync(shop.Url("/own"), CancellationToken.None)).Status);
        }

        Assert.DoesNotContain("Headless", seen);
        Assert.Contains("Chrome/", seen);

        await using (var configured = Create(new ScraperOptions { Browser = new BrowserScraperOptions { UserAgent = "ShopCompare/2.0" } }))
        {
            Assert.Equal(PageStatus.Ok, (await configured.GetAsync(shop.Url("/configured"), CancellationToken.None)).Status);
        }

        Assert.Equal("ShopCompare/2.0", seen);
    }

    [BrowserFact]
    public async Task A_page_that_navigates_itself_after_loading_is_read_on_the_page_that_replaced_it()
    {
        // Noon does this: the document is replaced a moment after DOMContentLoaded, destroying it under a read.
        await using var shop = await LocalServer.StartAsync("127.0.0.1", async ctx =>
        {
            ctx.Response.ContentType = "text/html";
            await ctx.Response.WriteAsync(
                ctx.Request.Path == "/second"
                    ? $"<html><body>{PriceJsonLd}</body></html>"
                    : "<html><body><script>setTimeout(function () { location.replace('/second'); }, 300);</script></body></html>");
        });
        await using var source = Create();

        var result = await source.GetAsync(shop.Url("/first"), CancellationToken.None);

        Assert.Equal(PageStatus.Ok, result.Status);
        Assert.Contains("application/ld+json", result.Html);
    }

    [BrowserFact]
    public async Task A_name_that_resolves_to_allowed_addresses_loads_and_one_the_policy_refuses_is_blocked()
    {
        await using var shop = await LocalServer.StartAsync("127.0.0.1", async ctx =>
        {
            ctx.Response.ContentType = "text/html";
            await ctx.Response.WriteAsync($"<html><body>{PriceJsonLd}</body></html>");
        });
        var named = new Uri($"http://localhost:{shop.Port}/");

        await using var allowing = Create(policy: new AnyLoopbackPolicy());
        await using var refusing = Create(policy: new NothingAllowedPolicy());

        Assert.Equal(PageStatus.Ok, (await allowing.GetAsync(named, CancellationToken.None)).Status);
        Assert.Equal(PageStatus.Blocked, (await refusing.GetAsync(named, CancellationToken.None)).Status);
    }

    // ---------- SSRF ----------

    [BrowserFact]
    public async Task Whatever_the_page_loads_from_the_forbidden_address_never_reaches_it_and_the_page_still_renders()
    {
        await using var internalNetwork = await LocalServer.StartAsync("127.0.0.2", ctx =>
        {
            ctx.Response.Headers.AccessControlAllowOrigin = "*";
            ctx.Response.ContentType = "text/javascript";
            return ctx.Response.WriteAsync("/* internal */");
        });
        var evil = $"http://127.0.0.2:{internalNetwork.Port}";
        await using var shop = await LocalServer.StartAsync("127.0.0.1", async ctx =>
        {
            ctx.Response.ContentType = "text/html";
            await ctx.Response.WriteAsync(
                $$"""
                <html><head>
                <script src="{{evil}}/s.js"></script>
                <link rel="stylesheet" href="{{evil}}/c.css">
                </head><body>
                <img src="{{evil}}/i.png">
                <iframe src="{{evil}}/frame.html"></iframe>
                <script>
                fetch('{{evil}}/f', { mode: 'no-cors' }).catch(function () {});
                var x = new XMLHttpRequest(); x.open('GET', '{{evil}}/x'); x.send();
                try { navigator.sendBeacon('{{evil}}/b', 'x'); } catch (e) {}
                try { new WebSocket('ws://127.0.0.2:{{internalNetwork.Port}}/ws'); } catch (e) {}
                try { var f = document.createElement('iframe'); document.body.appendChild(f); new f.contentWindow.WebSocket('ws://127.0.0.2:{{internalNetwork.Port}}/ws-frame'); } catch (e) {}
                try {
                    new Worker(URL.createObjectURL(new Blob(["fetch('{{evil}}/w', { mode: 'no-cors' }).catch(function () {}); new WebSocket('ws://127.0.0.2:{{internalNetwork.Port}}/ws-worker');"])));
                } catch (e) {}
                try { window.open('{{evil}}/popup'); } catch (e) {}
                setTimeout(function () {
                    var s = document.createElement('span');
                    s.setAttribute('itemprop', 'price');
                    s.setAttribute('content', '12.50');
                    document.body.appendChild(s);
                }, 800);
                </script></body></html>
                """);
        });
        await using var source = Create();

        var result = await source.GetAsync(shop.Url("/"), CancellationToken.None);

        Assert.Equal(PageStatus.Ok, result.Status);
        Assert.Contains("12.50", result.Html);
        Assert.True(internalNetwork.Hits == 0, internalNetwork.Paths);
    }

    [BrowserFact]
    public async Task Navigating_straight_to_the_forbidden_address_is_Blocked_without_a_request()
    {
        await using var internalNetwork = await LocalServer.StartAsync("127.0.0.2", ctx => ctx.Response.WriteAsync("internal"));
        await using var source = Create();

        var result = await source.GetAsync(internalNetwork.Url("/admin"), CancellationToken.None);

        Assert.Equal(PageStatus.Blocked, result.Status);
        Assert.True(internalNetwork.Hits == 0, internalNetwork.Paths);
    }

    [BrowserFact]
    public async Task A_redirect_from_the_allowed_server_to_the_forbidden_one_is_Blocked_without_a_request()
    {
        await using var internalNetwork = await LocalServer.StartAsync("127.0.0.2", ctx => ctx.Response.WriteAsync("internal"));
        await using var shop = await LocalServer.StartAsync("127.0.0.1", ctx =>
        {
            ctx.Response.Redirect(internalNetwork.Url("/metadata").AbsoluteUri);
            return Task.CompletedTask;
        });
        await using var source = Create();

        var result = await source.GetAsync(shop.Url("/go"), CancellationToken.None);

        Assert.Equal(PageStatus.Blocked, result.Status);
        Assert.Equal(1, shop.Hits);
        Assert.True(internalNetwork.Hits == 0, internalNetwork.Paths);
    }

    // ---------- how the answer maps ----------

    [BrowserTheory]
    [InlineData(404, "text/html", PageStatus.NotFound)]
    [InlineData(410, "text/html", PageStatus.NotFound)]
    [InlineData(403, "text/html", PageStatus.Refused)]
    [InlineData(500, "text/html", PageStatus.Failed)]
    [InlineData(200, "application/json", PageStatus.NotAPage)]
    [InlineData(200, "application/octet-stream", PageStatus.NotAPage)]
    public async Task The_answer_of_the_main_document_maps_to_a_status(int status, string contentType, PageStatus expected)
    {
        await using var shop = await LocalServer.StartAsync("127.0.0.1", async ctx =>
        {
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = contentType;
            await ctx.Response.WriteAsync(contentType == "application/json" ? """{"price":10}""" : "<html><body>x</body></html>");
        });
        await using var source = Create();

        var result = await source.GetAsync(shop.Url("/p"), CancellationToken.None);

        Assert.Equal(expected, result.Status);
        Assert.Null(result.Html);
    }

    [BrowserFact]
    public async Task A_connection_that_is_refused_is_Unreachable()
    {
        int closedPort;
        await using (var shop = await LocalServer.StartAsync("127.0.0.1", ctx => Task.CompletedTask))
        {
            closedPort = shop.Port;
        }

        await using var source = Create();

        var result = await source.GetAsync(new Uri($"http://127.0.0.1:{closedPort}/"), CancellationToken.None);

        Assert.Equal(PageStatus.Unreachable, result.Status);
    }

    [BrowserFact]
    public async Task A_rendered_page_longer_than_the_limit_is_TooLarge_and_one_within_it_is_not()
    {
        var limit = new ScraperOptions { MaxPageKilobytes = 256 }.MaxPageBytes;
        await using var shop = await LocalServer.StartAsync("127.0.0.1", async ctx =>
        {
            var length = ctx.Request.Path == "/big" ? limit + 50_000 : limit - 50_000;
            ctx.Response.ContentType = "text/html";
            await ctx.Response.WriteAsync($"<html><body>{PriceJsonLd}<p>{new string('a', length)}</p></body></html>");
        });
        await using var source = Create(new ScraperOptions { MaxPageKilobytes = 256 });

        Assert.Equal(PageStatus.TooLarge, (await source.GetAsync(shop.Url("/big"), CancellationToken.None)).Status);
        Assert.Equal(PageStatus.Ok, (await source.GetAsync(shop.Url("/small"), CancellationToken.None)).Status);
    }

    // ---------- time budget, cancellation, cleanup ----------

    [BrowserFact]
    public async Task A_page_that_never_finishes_loading_ends_as_TimedOut_in_time_with_no_browser_or_profile_left()
    {
        await using var shop = await LocalServer.StartAsync("127.0.0.1", HoldForever);
        await using var source = Create(new ScraperOptions { Browser = new BrowserScraperOptions { TimeoutSeconds = 10 } });

        var clock = Stopwatch.StartNew();
        var call = source.GetAsync(shop.Url("/hang"), CancellationToken.None);

        // Proves the leftover check below can see this browser at all: it is running right now.
        Assert.True(
            await WaitUntilAsync(() => BrowserProcessCount() > 0, TimeSpan.FromSeconds(8)),
            "no browser process of the scraper was seen while the page was loading");

        var result = await call;
        clock.Stop();

        Assert.Equal(PageStatus.TimedOut, result.Status);
        Assert.InRange(clock.Elapsed.TotalSeconds, 9.5, 20);
        await AssertNothingLeftAsync();
    }

    [BrowserFact]
    public async Task A_cancelled_token_ends_with_OperationCanceledException_and_no_browser_or_profile_left()
    {
        await using var shop = await LocalServer.StartAsync("127.0.0.1", HoldForever);
        await using var source = Create();
        using var cts = new CancellationTokenSource();

        var call = source.GetAsync(shop.Url("/hang"), cts.Token);
        Assert.True(await WaitUntilAsync(() => shop.Hits > 0, TimeSpan.FromSeconds(20)), "the browser never asked for the page");
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        await AssertNothingLeftAsync();
    }

    [BrowserFact]
    public async Task A_token_cancelled_while_waiting_for_the_turn_throws_without_disturbing_the_call_that_holds_it()
    {
        await using var shop = await LocalServer.StartAsync("127.0.0.1", async ctx =>
        {
            await Task.Delay(1500);
            ctx.Response.ContentType = "text/html";
            await ctx.Response.WriteAsync($"<html><body>{PriceJsonLd}</body></html>");
        });
        await using var source = Create();
        using var waiting = new CancellationTokenSource();

        var first = source.GetAsync(shop.Url("/a"), CancellationToken.None);
        Assert.True(await WaitUntilAsync(() => shop.Hits > 0, TimeSpan.FromSeconds(20)));
        var second = source.GetAsync(shop.Url("/b"), waiting.Token);
        await waiting.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        Assert.Equal(PageStatus.Ok, (await first).Status);
        Assert.Equal(1, shop.Hits);
    }

    [BrowserFact]
    public async Task Calls_in_a_row_share_no_state_and_a_concurrent_call_waits_for_its_turn()
    {
        var cookies = new List<string>();
        var inFlight = 0;
        var maxInFlight = 0;
        await using var shop = await LocalServer.StartAsync("127.0.0.1", async ctx =>
        {
            ctx.Response.ContentType = "text/html";
            if (ctx.Request.Path == "/cookie")
            {
                lock (cookies)
                {
                    cookies.Add(ctx.Request.Headers.Cookie.ToString());
                }

                ctx.Response.Headers.SetCookie = "seen=1; Path=/; Max-Age=3600";
            }
            else if (ctx.Request.Path == "/slow")
            {
                var now = Interlocked.Increment(ref inFlight);
                InterlockedMax(ref maxInFlight, now);
                await Task.Delay(1500);
                Interlocked.Decrement(ref inFlight);
            }

            await ctx.Response.WriteAsync($"<html><body>{PriceJsonLd}</body></html>");
        });
        await using var source = Create();

        Assert.Equal(PageStatus.Ok, (await source.GetAsync(shop.Url("/cookie"), CancellationToken.None)).Status);
        Assert.Equal(PageStatus.Ok, (await source.GetAsync(shop.Url("/cookie"), CancellationToken.None)).Status);

        var both = await Task.WhenAll(
            source.GetAsync(shop.Url("/slow"), CancellationToken.None),
            source.GetAsync(shop.Url("/slow"), CancellationToken.None));

        Assert.Equal(["", ""], cookies);
        Assert.All(both, r => Assert.Equal(PageStatus.Ok, r.Status));
        Assert.Equal(1, Volatile.Read(ref maxInFlight));
    }

    // ---------- helpers ----------

    private static BrowserPageSource Create(ScraperOptions? options = null, IAddressPolicy? policy = null) =>
        new(options ?? new ScraperOptions(), policy ?? new LoopbackOnlyPolicy(), NullLogger<BrowserPageSource>.Instance);

    private static async Task HoldForever(HttpContext ctx)
    {
        try
        {
            await Task.Delay(Timeout.Infinite, ctx.RequestAborted);
        }
        catch (OperationCanceledException)
        {
            // The browser went away: that is what the test is after.
        }
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while (value > (current = Volatile.Read(ref target)))
        {
            if (Interlocked.CompareExchange(ref target, value, current) == current)
            {
                return;
            }
        }
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < timeout)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(100);
        }

        return condition();
    }

    private static string ProfileRoot => Path.Combine(Path.GetTempPath(), "luma-price-scraper");

    private static async Task AssertNothingLeftAsync()
    {
        Assert.True(
            await WaitUntilAsync(() => BrowserProcessCount() == 0, TimeSpan.FromSeconds(5)),
            "a browser process started by the scraper is still running");

        var profiles = Directory.Exists(ProfileRoot) ? Directory.GetDirectories(ProfileRoot) : [];
        Assert.Empty(profiles);
    }

    /// <summary>
    /// Browser processes started by the scraper, found by their command line: every one of them was given a user-data
    /// directory under <c>luma-price-scraper</c>.
    /// </summary>
    private static int BrowserProcessCount()
    {
        if (OperatingSystem.IsWindows())
        {
            // The marker is split so that this very command line does not contain it.
            var start = new ProcessStartInfo("powershell")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            start.ArgumentList.Add("-NoProfile");
            start.ArgumentList.Add("-NonInteractive");
            start.ArgumentList.Add("-Command");
            start.ArgumentList.Add(
                "(Get-CimInstance Win32_Process | Where-Object { $_.CommandLine -like ('*luma-price-' + 'scraper*') } | Measure-Object).Count");

            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return int.Parse(output.Trim());
        }

        var count = 0;
        foreach (var directory in Directory.GetDirectories("/proc"))
        {
            try
            {
                var commandLine = File.ReadAllText(Path.Combine(directory, "cmdline"));
                if (commandLine.Contains("luma-price-scraper", StringComparison.Ordinal))
                {
                    count++;
                }
            }
            catch (IOException)
            {
                // The process ended while it was being looked at.
            }
            catch (UnauthorizedAccessException)
            {
                // Not ours to look at.
            }
        }

        return count;
    }

    private sealed class LoopbackOnlyPolicy : IAddressPolicy
    {
        public bool IsAllowed(IPAddress address) => address.Equals(IPAddress.Loopback);
    }

    private sealed class AnyLoopbackPolicy : IAddressPolicy
    {
        public bool IsAllowed(IPAddress address) => IPAddress.IsLoopback(address);
    }

    private sealed class NothingAllowedPolicy : IAddressPolicy
    {
        public bool IsAllowed(IPAddress address) => false;
    }

    private sealed class ListLogger : ILogger<BrowserPageSource>
    {
        private readonly List<string> _warnings = [];

        public IReadOnlyList<string> Warnings
        {
            get
            {
                lock (_warnings)
                {
                    return [.. _warnings];
                }
            }
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Warning)
            {
                lock (_warnings)
                {
                    _warnings.Add(formatter(state, exception));
                }
            }
        }
    }

    /// <summary>A Kestrel server on one loopback address with a hit counter.</summary>
    private sealed class LocalServer : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly List<string> _requests = [];
        private int _hits;

        /// <summary>What was asked for, for the message of a failed "never reached" assertion.</summary>
        public string Paths
        {
            get
            {
                lock (_requests)
                {
                    return string.Join(", ", _requests);
                }
            }
        }

        private LocalServer(WebApplication app, string host, int port)
        {
            _app = app;
            Host = host;
            Port = port;
        }

        public string Host { get; }

        public int Port { get; }

        public int Hits => Volatile.Read(ref _hits);

        public Uri Url(string path) => new($"http://{Host}:{Port}{path}");

        public static async Task<LocalServer> StartAsync(string host, RequestDelegate handler)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Parse(host), 0));
            var app = builder.Build();

            LocalServer? server = null;
            app.Run(context =>
            {
                Interlocked.Increment(ref server!._hits);
                lock (server._requests)
                {
                    server._requests.Add($"{context.Request.Method} {context.Request.Path}");
                }

                return handler(context);
            });
            await app.StartAsync();

            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            server = new LocalServer(app, host, new Uri(address).Port);
            return server;
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync(TimeSpan.FromSeconds(2));
            await _app.DisposeAsync();
        }
    }
}
