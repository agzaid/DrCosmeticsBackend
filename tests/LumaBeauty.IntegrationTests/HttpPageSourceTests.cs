using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using LumaBeauty.Application.Common;
using LumaBeauty.Infrastructure.PriceScraping;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// The plain-request page source against small local servers. The address is typed by an administrator and the answer
/// comes from a stranger's server, so the limits are the point: where it may connect, how far it follows, how much it
/// reads and for how long. 127.0.0.1 plays the shop; 127.0.0.2 (also this machine) plays the forbidden network.
/// </summary>
public sealed class HttpPageSourceTests
{
    static HttpPageSourceTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    /// <summary>Only 127.0.0.1, on the shop's own port: the shop is reachable, everything else is "the internal network".</summary>
    private sealed class ShopOnlyPolicy : IAddressPolicy
    {
        private readonly int _port;

        public ShopOnlyPolicy(int port) => _port = port;

        public bool IsAllowed(IPAddress address) => address.Equals(IPAddress.Loopback);

        public bool IsAllowedPort(int port) => port == _port;
    }

    /// <summary>The application's own address classification, on any port, so a local server can be the target.</summary>
    private sealed class RealClassificationPolicy : IAddressPolicy
    {
        public bool IsAllowed(IPAddress address) => PublicAddress.IsPublic(address);

        public bool IsAllowedPort(int port) => true;
    }

    private sealed class NothingAllowedPolicy : IAddressPolicy
    {
        public bool IsAllowed(IPAddress address) => false;
    }

    private sealed class Shop : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly int[] _hits;

        private Shop(WebApplication app, int port, int[] hits)
        {
            _app = app;
            Port = port;
            _hits = hits;
        }

        public int Port { get; }

        public int Hits => Volatile.Read(ref _hits[0]);

        public Uri Url(string path) => new($"http://127.0.0.1:{Port}{path}");

        public static async Task<Shop> StartAsync(Action<WebApplication> routes)
        {
            var hits = new int[1];
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();
            app.Use(async (context, next) =>
            {
                Interlocked.Increment(ref hits[0]);
                await next();
            });
            routes(app);
            await app.StartAsync();

            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            return new Shop(app, new Uri(address).Port, hits);
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    private static HttpPageSource Create(IAddressPolicy policy, ScraperOptions? options = null) =>
        new(options ?? new ScraperOptions(), policy, NullLogger<HttpPageSource>.Instance);

    private static IResult Html(string html) => Results.Content(html, "text/html; charset=utf-8");

    // ------------------------------------------------------------------------------------------- what is sent

    [Fact]
    public async Task A_page_is_asked_for_with_the_configured_user_agent_and_no_cookie_ever_comes_back()
    {
        var seen = new List<(string? Agent, string? Cookie, string? Accept)>();
        await using var shop = await Shop.StartAsync(app => app.MapGet("/p", (HttpContext context) =>
        {
            seen.Add((context.Request.Headers.UserAgent, context.Request.Headers.Cookie, context.Request.Headers.Accept));
            context.Response.Cookies.Append("session", "abc");
            return Html("<html>ok</html>");
        }));
        using var source = Create(new ShopOnlyPolicy(shop.Port), new ScraperOptions { UserAgent = "ShopCompare/1.0 (test)" });

        var first = await source.GetAsync(shop.Url("/p"), CancellationToken.None);
        var second = await source.GetAsync(shop.Url("/p"), CancellationToken.None);

        Assert.Equal(PageStatus.Ok, first.Status);
        Assert.Equal("<html>ok</html>", first.Html);
        Assert.Equal(PageStatus.Ok, second.Status);
        Assert.Equal("ShopCompare/1.0 (test)", seen[0].Agent);
        Assert.Contains("text/html", seen[0].Accept);
        Assert.Null(seen[1].Cookie);
    }

    // --------------------------------------------------------------------------------------- redirects

    [Fact]
    public async Task Redirects_are_followed_by_hand_absolute_or_relative_and_the_last_page_is_the_answer()
    {
        await using var shop = await Shop.StartAsync(app =>
        {
            app.MapGet("/a", (HttpContext context) => Results.Redirect("/b", permanent: false));
            app.MapGet("/b", (HttpContext context) => Results.Redirect($"http://127.0.0.1:{context.Connection.LocalPort}/c", permanent: true));
            app.MapGet("/c", (HttpContext context) => Results.Redirect("d", preserveMethod: true));
            app.MapGet("/d", () => Html("<html>arrived</html>"));
        });
        using var source = Create(new ShopOnlyPolicy(shop.Port));

        var result = await source.GetAsync(shop.Url("/a"), CancellationToken.None);

        Assert.Equal(PageStatus.Ok, result.Status);
        Assert.Equal("<html>arrived</html>", result.Html);
    }

    [Fact]
    public async Task A_redirect_to_an_address_the_policy_forbids_is_blocked_and_never_followed()
    {
        await using var shop = await Shop.StartAsync(app =>
            app.MapGet("/r", (HttpContext context) => Results.Redirect($"http://127.0.0.2:{context.Connection.LocalPort}/secret")));
        using var source = Create(new ShopOnlyPolicy(shop.Port));

        var result = await source.GetAsync(shop.Url("/r"), CancellationToken.None);

        // Blocked, not Unreachable: the policy said no before any connection was tried.
        Assert.Equal(PageStatus.Blocked, result.Status);
    }

    [Fact]
    public async Task A_shop_that_redirects_forever_is_given_up_on()
    {
        await using var shop = await Shop.StartAsync(app => app.MapGet("/loop", () => Results.Redirect("/loop")));
        using var source = Create(new ShopOnlyPolicy(shop.Port));

        var result = await source.GetAsync(shop.Url("/loop"), CancellationToken.None);

        Assert.Equal(PageStatus.Failed, result.Status);
        Assert.InRange(shop.Hits, 2, 10);
    }

    [Theory]
    [InlineData("ftp://127.0.0.1/x")]
    [InlineData("file:///c:/windows/win.ini")]
    [InlineData("http://user:pass@127.0.0.1/x")]
    public async Task A_redirect_to_another_scheme_or_with_credentials_is_refused(string target)
    {
        await using var shop = await Shop.StartAsync(app => app.MapGet("/r", () => Results.Redirect(target)));
        using var source = Create(new ShopOnlyPolicy(shop.Port));

        var result = await source.GetAsync(shop.Url("/r"), CancellationToken.None);

        Assert.Equal(PageStatus.Failed, result.Status);
    }

    [Fact]
    public async Task A_redirect_to_a_port_the_policy_does_not_allow_is_refused_without_connecting()
    {
        await using var other = await Shop.StartAsync(app => app.MapGet("/x", () => Html("<html>other</html>")));
        await using var shop = await Shop.StartAsync(app =>
            app.MapGet("/r", () => Results.Redirect($"http://127.0.0.1:{other.Port}/x")));
        using var source = Create(new ShopOnlyPolicy(shop.Port));

        var result = await source.GetAsync(shop.Url("/r"), CancellationToken.None);

        Assert.Equal(PageStatus.Failed, result.Status);
        Assert.Equal(0, other.Hits);
    }

    // ------------------------------------------------------------------------------------------- the policy

    [Fact]
    public async Task The_real_classification_refuses_the_servers_own_loopback_even_though_something_is_listening()
    {
        await using var shop = await Shop.StartAsync(app => app.MapGet("/", () => Html("<html>secret</html>")));
        using var source = Create(new RealClassificationPolicy());

        var result = await source.GetAsync(shop.Url("/"), CancellationToken.None);

        Assert.Equal(PageStatus.Blocked, result.Status);
        Assert.Equal(0, shop.Hits);
    }

    [Fact]
    public async Task A_name_is_checked_by_what_it_resolves_to_and_an_ip_literal_by_itself()
    {
        await using var shop = await Shop.StartAsync(app => app.MapGet("/", () => Html("<html>x</html>")));
        using var source = Create(new NothingAllowedPolicy());

        Assert.Equal(PageStatus.Blocked, (await source.GetAsync(new Uri($"http://localhost:{shop.Port}/"), CancellationToken.None)).Status);
        Assert.Equal(PageStatus.Blocked, (await source.GetAsync(shop.Url("/"), CancellationToken.None)).Status);
        Assert.Equal(PageStatus.Blocked, (await source.GetAsync(new Uri($"http://[::1]:{shop.Port}/"), CancellationToken.None)).Status);
        Assert.Equal(0, shop.Hits);
    }

    [Theory]
    [InlineData(80, true)]
    [InlineData(443, true)]
    [InlineData(8080, false)]
    [InlineData(8443, false)]
    [InlineData(22, false)]
    [InlineData(0, false)]
    public void The_application_policy_only_lets_a_plain_request_go_to_the_webs_own_ports(int port, bool allowed) =>
        Assert.Equal(allowed, new PublicAddressPolicy().IsAllowedPort(port));

    // ---------------------------------------------------------------------------------------- the answer

    [Theory]
    [InlineData(404, PageStatus.NotFound)]
    [InlineData(410, PageStatus.NotFound)]
    [InlineData(401, PageStatus.Refused)]
    [InlineData(403, PageStatus.Refused)]
    [InlineData(429, PageStatus.Refused)]
    [InlineData(451, PageStatus.Refused)]
    [InlineData(503, PageStatus.Refused)]
    [InlineData(500, PageStatus.Failed)]
    [InlineData(502, PageStatus.Failed)]
    [InlineData(418, PageStatus.Failed)]
    public async Task An_error_status_is_told_apart_into_what_the_administrator_can_act_on(int status, PageStatus expected)
    {
        await using var shop = await Shop.StartAsync(app => app.MapGet("/s", () => Results.Content("<html>nope</html>", "text/html", statusCode: status)));
        using var source = Create(new ShopOnlyPolicy(shop.Port));

        var result = await source.GetAsync(shop.Url("/s"), CancellationToken.None);

        Assert.Equal(expected, result.Status);
        Assert.Null(result.Html);
    }

    [Theory]
    [InlineData("application/json")]
    [InlineData("image/png")]
    [InlineData("application/pdf")]
    [InlineData("text/plain")]
    public async Task Anything_that_is_not_a_web_page_is_not_read(string contentType)
    {
        await using var shop = await Shop.StartAsync(app => app.MapGet("/c", () => Results.Content("{\"price\":1}", contentType)));
        using var source = Create(new ShopOnlyPolicy(shop.Port));

        Assert.Equal(PageStatus.NotAPage, (await source.GetAsync(shop.Url("/c"), CancellationToken.None)).Status);
    }

    [Fact]
    public async Task Xhtml_and_a_page_that_names_no_type_are_read()
    {
        await using var shop = await Shop.StartAsync(app =>
        {
            app.MapGet("/x", () => Results.Content("<html>x</html>", "application/xhtml+xml"));
            app.MapGet("/none", async (HttpContext context) => await context.Response.WriteAsync("<html>none</html>"));
        });
        using var source = Create(new ShopOnlyPolicy(shop.Port));

        Assert.Equal("<html>x</html>", (await source.GetAsync(shop.Url("/x"), CancellationToken.None)).Html);
        Assert.Equal(PageStatus.Ok, (await source.GetAsync(shop.Url("/none"), CancellationToken.None)).Status);
    }

    // ------------------------------------------------------------------------------------------- the limits

    [Fact]
    public async Task A_page_up_to_the_ceiling_is_read_and_one_byte_more_is_too_large()
    {
        const int limit = 256 * 1024;
        await using var shop = await Shop.StartAsync(app =>
        {
            app.MapGet("/exact", () => Html(new string('a', limit)));
            app.MapGet("/over", () => Html(new string('a', limit + 1)));
            app.MapGet("/chunked", async (HttpContext context) =>
            {
                context.Response.ContentType = "text/html";
                for (var chunk = 0; chunk < 40; chunk++)
                {
                    await context.Response.WriteAsync(new string('b', 10 * 1024));
                    await context.Response.Body.FlushAsync();
                }
            });
        });
        using var source = Create(new ShopOnlyPolicy(shop.Port), new ScraperOptions { MaxPageKilobytes = 256 });

        var exact = await source.GetAsync(shop.Url("/exact"), CancellationToken.None);
        Assert.Equal(PageStatus.Ok, exact.Status);
        Assert.Equal(limit, exact.Html!.Length);
        Assert.Equal(PageStatus.TooLarge, (await source.GetAsync(shop.Url("/over"), CancellationToken.None)).Status);

        // No Content-Length to go by: the read itself has to stop at the ceiling.
        Assert.Equal(PageStatus.TooLarge, (await source.GetAsync(shop.Url("/chunked"), CancellationToken.None)).Status);
    }

    [Fact]
    public async Task A_small_download_that_unpacks_to_a_huge_page_is_too_large()
    {
        // 8 MB of one letter compresses to a few kilobytes: the ceiling counts the page after it is unpacked.
        byte[] bomb;
        await using (var packed = new MemoryStream())
        {
            await using (var gzip = new GZipStream(packed, CompressionLevel.SmallestSize, leaveOpen: true))
            {
                await gzip.WriteAsync(Encoding.ASCII.GetBytes(new string('a', 8 * 1024 * 1024)));
            }

            bomb = packed.ToArray();
        }

        Assert.True(bomb.Length < 64 * 1024, $"the bomb should be small on the wire, was {bomb.Length} bytes");
        await using var shop = await Shop.StartAsync(app => app.MapGet("/bomb", async (HttpContext context) =>
        {
            context.Response.ContentType = "text/html";
            context.Response.Headers.ContentEncoding = "gzip";
            await context.Response.Body.WriteAsync(bomb);
        }));
        using var source = Create(new ShopOnlyPolicy(shop.Port), new ScraperOptions { MaxPageKilobytes = 256 });

        Assert.Equal(PageStatus.TooLarge, (await source.GetAsync(shop.Url("/bomb"), CancellationToken.None)).Status);
    }

    [Fact]
    public async Task A_shop_that_never_answers_is_timed_out_and_a_cancelled_caller_is_not_told_it_timed_out()
    {
        await using var shop = await Shop.StartAsync(app => app.MapGet("/slow", async (HttpContext context) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(60), context.RequestAborted);
            return Html("<html>late</html>");
        }));
        using var source = Create(new ShopOnlyPolicy(shop.Port), new ScraperOptions { TimeoutSeconds = 5 });

        var clock = Stopwatch.StartNew();
        var result = await source.GetAsync(shop.Url("/slow"), CancellationToken.None);

        Assert.Equal(PageStatus.TimedOut, result.Status);
        Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(15));

        using var impatient = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.GetAsync(shop.Url("/slow"), impatient.Token));
    }

    [Fact]
    public async Task A_port_nobody_listens_on_is_unreachable()
    {
        int port;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
        }

        using var source = Create(new ShopOnlyPolicy(port));

        var result = await source.GetAsync(new Uri($"http://127.0.0.1:{port}/"), CancellationToken.None);

        Assert.Equal(PageStatus.Unreachable, result.Status);
    }

    // ------------------------------------------------------------------------------------------ the text

    [Fact]
    public async Task The_pages_charset_decides_how_its_bytes_are_read_and_an_unknown_one_falls_back_to_utf8()
    {
        const string arabic = "<html><body>كريم نيفيا</body></html>";
        await using var shop = await Shop.StartAsync(app =>
        {
            app.MapGet("/1256", async (HttpContext context) =>
            {
                context.Response.ContentType = "text/html; charset=windows-1256";
                await context.Response.Body.WriteAsync(Encoding.GetEncoding(1256).GetBytes(arabic));
            });
            app.MapGet("/utf8", async (HttpContext context) =>
            {
                context.Response.ContentType = "text/html; charset=utf-8";
                await context.Response.Body.WriteAsync(Encoding.UTF8.GetBytes(arabic));
            });
            app.MapGet("/klingon", async (HttpContext context) =>
            {
                context.Response.ContentType = "text/html; charset=klingon-9";
                await context.Response.Body.WriteAsync(Encoding.UTF8.GetBytes("<html>EGP 82.00</html>"));
            });
        });
        using var source = Create(new ShopOnlyPolicy(shop.Port));

        Assert.Equal(arabic, (await source.GetAsync(shop.Url("/1256"), CancellationToken.None)).Html);
        Assert.Equal(arabic, (await source.GetAsync(shop.Url("/utf8"), CancellationToken.None)).Html);

        var unknown = await source.GetAsync(shop.Url("/klingon"), CancellationToken.None);
        Assert.Equal(PageStatus.Ok, unknown.Status);
        Assert.Equal("<html>EGP 82.00</html>", unknown.Html);
    }
}
