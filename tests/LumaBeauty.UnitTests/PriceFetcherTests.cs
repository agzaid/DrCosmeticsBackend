using LumaBeauty.Application.Administration;
using LumaBeauty.Infrastructure.PriceScraping;
using Microsoft.Extensions.Logging.Abstractions;

namespace LumaBeauty.UnitTests;

/// <summary>
/// How the price scraper combines its ways of getting a page: a plain request first, a real browser only when that did
/// not find a price, and nothing further when no other way could help.
/// </summary>
public sealed class PriceFetcherTests
{
    private static readonly Uri Shop = new("https://www.carrefouregypt.com/mafegy/en/nivea-soft-cream-200m/p/23289");

    private const string PricePage =
        """<html><head><script type="application/ld+json">{"@type":"Product","name":"Soft cream 200 ml","offers":{"price":"131.99","priceCurrency":"EGP"}}</script></head><body></body></html>""";

    // What Carrefour sends a plain client once it has decided it is a bot: a page that is not empty of tags, only of content.
    private const string EmptyPage = "<!DOCTYPE html>\n<html>\n<body>\n<p></p>\n</body>\n</html>";

    private sealed class StubSource : IPageSource
    {
        private readonly Func<Uri, CancellationToken, Task<PageResult>> _get;

        public StubSource(string engine, Func<Uri, CancellationToken, Task<PageResult>> get, bool available = true)
        {
            Engine = engine;
            _get = get;
            IsAvailable = available;
        }

        public string Engine { get; }

        public bool IsAvailable { get; }

        public int Calls { get; private set; }

        public Uri? LastUrl { get; private set; }

        public async Task<PageResult> GetAsync(Uri url, CancellationToken cancellationToken)
        {
            Calls++;
            LastUrl = url;
            return await _get(url, cancellationToken);
        }
    }

    private static StubSource Answering(string engine, PageResult page, bool available = true) =>
        new(engine, (_, _) => Task.FromResult(page), available);

    private static PriceFetcher Fetcher(params IPageSource[] sources) =>
        new(sources, NullLogger<PriceFetcher>.Instance);

    [Fact]
    public async Task A_plain_request_that_finds_the_price_is_enough_and_no_browser_is_started()
    {
        var http = Answering("http", PageResult.Ok(PricePage));
        var browser = Answering("browser", PageResult.Ok(PricePage));

        var result = await Fetcher(http, browser).FetchAsync(Shop);

        Assert.Equal(PriceFetchStatus.Found, result.Status);
        var reading = result.Reading!;
        Assert.Equal((131.99m, "EGP", "json-ld", "http", "Soft cream 200 ml"), (reading.Price, reading.Currency, reading.Strategy, reading.Engine, reading.Title));
        Assert.Equal(0, browser.Calls);
    }

    [Fact]
    public async Task A_browser_is_tried_when_the_plain_answer_is_a_page_without_a_price()
    {
        var http = Answering("http", PageResult.Ok(EmptyPage));
        var browser = Answering("browser", PageResult.Ok(PricePage));

        var result = await Fetcher(http, browser).FetchAsync(Shop);

        Assert.Equal(PriceFetchStatus.Found, result.Status);
        Assert.Equal("browser", result.Reading!.Engine);
        Assert.Equal((1, 1), (http.Calls, browser.Calls));
    }

    [Theory]
    [InlineData(PageStatus.Refused)]
    [InlineData(PageStatus.TimedOut)]
    [InlineData(PageStatus.Failed)]
    public async Task A_browser_is_tried_when_the_plain_request_was_refused_timed_out_or_failed(PageStatus plain)
    {
        var browser = Answering("browser", PageResult.Ok(PricePage));

        var result = await Fetcher(Answering("http", PageResult.Failure(plain)), browser).FetchAsync(Shop);

        Assert.Equal(PriceFetchStatus.Found, result.Status);
        Assert.Equal(1, browser.Calls);
    }

    [Theory]
    [InlineData(PageStatus.Blocked, PriceFetchStatus.Blocked)]
    [InlineData(PageStatus.NotFound, PriceFetchStatus.NotFound)]
    [InlineData(PageStatus.Unreachable, PriceFetchStatus.Unreachable)]
    [InlineData(PageStatus.TooLarge, PriceFetchStatus.TooLarge)]
    [InlineData(PageStatus.NotAPage, PriceFetchStatus.NotAPage)]
    public async Task Nothing_a_browser_could_fix_ends_the_search_at_once(PageStatus plain, PriceFetchStatus expected)
    {
        var browser = Answering("browser", PageResult.Ok(PricePage));

        var result = await Fetcher(Answering("http", PageResult.Failure(plain)), browser).FetchAsync(Shop);

        Assert.Equal(expected, result.Status);
        Assert.Null(result.Reading);
        Assert.Equal(0, browser.Calls);
    }

    [Fact]
    public async Task A_browser_that_cannot_start_does_not_hide_why_the_plain_request_failed()
    {
        var refused = await Fetcher(
            Answering("http", PageResult.Failure(PageStatus.Refused)),
            Answering("browser", PageResult.Failure(PageStatus.Failed))).FetchAsync(Shop);
        var noPrice = await Fetcher(
            Answering("http", PageResult.Ok(EmptyPage)),
            Answering("browser", PageResult.Failure(PageStatus.Failed))).FetchAsync(Shop);

        Assert.Equal(PriceFetchStatus.Refused, refused.Status);
        Assert.Equal(PriceFetchStatus.NoPrice, noPrice.Status);
    }

    [Fact]
    public async Task What_the_browser_saw_is_the_last_word_when_it_got_further_than_the_plain_request()
    {
        var timedOut = await Fetcher(
            Answering("http", PageResult.Failure(PageStatus.Refused)),
            Answering("browser", PageResult.Failure(PageStatus.TimedOut))).FetchAsync(Shop);
        var noPrice = await Fetcher(
            Answering("http", PageResult.Failure(PageStatus.Refused)),
            Answering("browser", PageResult.Ok(EmptyPage))).FetchAsync(Shop);

        Assert.Equal(PriceFetchStatus.TimedOut, timedOut.Status);
        Assert.Equal(PriceFetchStatus.NoPrice, noPrice.Status);
    }

    [Fact]
    public async Task A_way_that_is_not_available_is_never_asked()
    {
        var browser = Answering("browser", PageResult.Ok(PricePage), available: false);

        var result = await Fetcher(Answering("http", PageResult.Ok(EmptyPage)), browser).FetchAsync(Shop);

        Assert.Equal(PriceFetchStatus.NoPrice, result.Status);
        Assert.Equal(0, browser.Calls);
    }

    [Fact]
    public async Task A_source_that_throws_does_not_take_the_check_down()
    {
        var broken = new StubSource("http", (_, _) => throw new InvalidOperationException("a bug in a page source"));
        var browser = Answering("browser", PageResult.Ok(PricePage));

        var recovered = await Fetcher(broken, browser).FetchAsync(Shop);
        var bothBroken = await Fetcher(
            broken,
            new StubSource("browser", (_, _) => throw new InvalidOperationException("another"))).FetchAsync(Shop);

        Assert.Equal(PriceFetchStatus.Found, recovered.Status);
        Assert.Equal("browser", recovered.Reading!.Engine);
        Assert.Equal(PriceFetchStatus.Failed, bothBroken.Status);
    }

    [Fact]
    public async Task Cancelling_ends_the_search_and_asks_nobody_else()
    {
        using var cancellation = new CancellationTokenSource();
        var http = new StubSource("http", (_, token) =>
        {
            cancellation.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.FromResult(PageResult.Ok(PricePage));
        });
        var browser = Answering("browser", PageResult.Ok(PricePage));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Fetcher(http, browser).FetchAsync(Shop, cancellation.Token));
        Assert.Equal(0, browser.Calls);

        var already = new CancellationToken(canceled: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Fetcher(Answering("http", PageResult.Ok(PricePage))).FetchAsync(Shop, already));
    }

    [Fact]
    public async Task The_page_is_read_as_the_address_it_came_from_so_marketplace_markup_is_only_read_on_its_own_host()
    {
        const string markup = """<span class="a-price priceToPay"><span class="a-offscreen">EGP130.00</span></span>""";
        var amazon = new Uri("https://www.amazon.eg/dp/B0088ZNVRS");

        var onAmazon = await Fetcher(Answering("http", PageResult.Ok(markup))).FetchAsync(amazon);
        var elsewhere = await Fetcher(Answering("http", PageResult.Ok(markup))).FetchAsync(new Uri("https://shop.example/p/1"));

        Assert.Equal(("markup", 130m), (onAmazon.Reading!.Strategy, onAmazon.Reading.Price));
        Assert.Equal(PriceFetchStatus.NoPrice, elsewhere.Status);
    }

    [Fact]
    public async Task The_sources_are_asked_in_the_order_they_were_registered_with_the_same_address()
    {
        var order = new List<string>();
        var first = new StubSource("first", (_, _) => { order.Add("first"); return Task.FromResult(PageResult.Ok(EmptyPage)); });
        var second = new StubSource("second", (_, _) => { order.Add("second"); return Task.FromResult(PageResult.Ok(PricePage)); });

        var result = await Fetcher(first, second).FetchAsync(Shop);

        Assert.Equal(new[] { "first", "second" }, order);
        Assert.Equal(Shop, second.LastUrl);
        Assert.Equal("second", result.Reading!.Engine);
    }
}
