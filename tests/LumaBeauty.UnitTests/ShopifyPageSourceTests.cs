using LumaBeauty.Application.Administration;
using LumaBeauty.Infrastructure.PriceScraping;
using Microsoft.Extensions.Logging.Abstractions;

namespace LumaBeauty.UnitTests;

public sealed class ShopifyPageSourceTests
{
    private static readonly Uri Product = new("https://shop.example/products/serum?variant=123");

    [Fact]
    public void Parses_shopify_price_in_integer_minor_units_as_egp()
    {
        var parsed = ShopifyProductParser.Parse("{\"title\":\"Hair Serum\",\"price\":27500}");

        Assert.NotNull(parsed);
        Assert.Equal(275m, parsed.Price);
        Assert.Equal("EGP", parsed.Currency);
        Assert.Equal("shopify-json", parsed.Strategy);
        Assert.Equal("Hair Serum", parsed.Title);
    }

    [Fact]
    public void Uses_price_min_when_shopify_price_is_missing()
    {
        var parsed = ShopifyProductParser.Parse("{\"price_min\":\"12950\"}");

        Assert.NotNull(parsed);
        Assert.Equal(129.50m, parsed.Price);
    }

    [Fact]
    public async Task Shopify_result_is_used_before_the_html_fallback()
    {
        var shopify = new StubSource("shopify", PageResult.Ok("{\"title\":\"Serum\",\"price\":27500}"));
        var html = new StubSource("http", PageResult.Ok(
            "<script type=\"application/ld+json\">{\"@type\":\"Product\",\"offers\":{\"price\":\"999\"}}</script>"));

        var result = await new PriceFetcher([shopify, html], NullLogger<PriceFetcher>.Instance).FetchAsync(Product);

        Assert.Equal(PriceFetchStatus.Found, result.Status);
        Assert.Equal(275m, result.Reading!.Price);
        Assert.Equal("shopify-json", result.Reading.Strategy);
        Assert.Equal("shopify", result.Reading.Engine);
        Assert.Equal(0, html.Calls);
    }

    [Fact]
    public async Task Html_is_used_when_the_shopify_payload_has_no_price()
    {
        var shopify = new StubSource("shopify", PageResult.Ok("{\"title\":\"Serum\"}"));
        var html = new StubSource("http", PageResult.Ok(
            "<script type=\"application/ld+json\">{\"@type\":\"Product\",\"offers\":{\"price\":\"999\"}}</script>"));

        var result = await new PriceFetcher([shopify, html], NullLogger<PriceFetcher>.Instance).FetchAsync(Product);

        Assert.Equal(PriceFetchStatus.Found, result.Status);
        Assert.Equal(999m, result.Reading!.Price);
        Assert.Equal("http", result.Reading.Engine);
        Assert.Equal(1, html.Calls);
    }

    private sealed class StubSource(string engine, PageResult result) : IPageSource
    {
        public string Engine { get; } = engine;
        public bool IsAvailable => true;
        public int Calls { get; private set; }

        public Task<PageResult> GetAsync(Uri url, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(result);
        }
    }
}
