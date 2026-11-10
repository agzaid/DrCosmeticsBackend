using System.Text;
using LumaBeauty.Infrastructure.PriceScraping;

namespace LumaBeauty.UnitTests;

public sealed class PricePageParserTests
{
    private static readonly Uri Shop = new("https://shop.example/p/1");

    private static string Page(string head, string body = "") =>
        $"<!DOCTYPE html><html><head>{head}</head><body>{body}</body></html>";

    private static string JsonLd(string json, string type = "application/ld+json") =>
        $"<script type=\"{type}\">{json}</script>";

    private static ParsedPrice Parsed(string html, Uri? url = null)
    {
        var result = PricePageParser.Parse(html, url ?? Shop);
        Assert.NotNull(result);
        return result;
    }

    // ------------------------------------------------------------ real structures

    [Fact]
    public void Carrefour_like_page_reads_the_string_price_of_its_only_json_ld_block()
    {
        var html = Page(
            "<title>Carrefour Egypt - Online</title>"
            + JsonLd("""
                {"@context":"https://schema.org/","@type":"Product","name":"Nivea   Body Lotion 400 ml","image":"https://x/y.jpg",
                 "offers":{"@type":"Offer","price":"131.99","priceCurrency":"EGP","availability":"https://schema.org/InStock"}}
                """),
            "<p>Free delivery from 500.00</p>");

        var result = Parsed(html);

        Assert.Equal(new ParsedPrice(131.99m, "EGP", "json-ld", "Nivea Body Lotion 400 ml"), result);
    }

    [Fact]
    public void Noon_like_page_takes_the_product_from_among_several_blocks_and_reads_a_numeric_price()
    {
        var html = Page(
            JsonLd("""{"@context":"https://schema.org","@type":"BreadcrumbList","itemListElement":[{"@type":"ListItem","position":1,"name":"Home"}]}""")
            + JsonLd("""{"@context":"https://schema.org","@type":"Organization","name":"noon","url":"https://www.noon.com"}""")
            + JsonLd("""{"@context":"https://schema.org","@type":"WebSite","name":"noon"}""")
            + JsonLd("""{"@context":"https://schema.org","@type":"Product","name":"Serum","offers":{"@type":"Offer","price":82,"priceCurrency":"EGP"}}""")
            + JsonLd("""{"@context":"https://schema.org","@type":"FAQPage","mainEntity":[]}"""));

        var result = Parsed(html);

        Assert.Equal(82m, result.Price);
        Assert.Equal("EGP", result.Currency);
        Assert.Equal("json-ld", result.Strategy);
        Assert.Equal("Serum", result.Title);
    }

    [Fact]
    public void Woocommerce_like_graph_uses_the_current_price_specification_not_the_list_price()
    {
        var html = Page(JsonLd("""
            {"@context":"https://schema.org","@graph":[
              {"@type":"Organization","name":"Shop"},
              {"@type":"WebSite","name":"Shop"},
              {"@type":"Product","name":"Cream","offers":[
                {"@type":"Offer","priceSpecification":[
                  {"@type":"UnitPriceSpecification","priceType":"https://schema.org/ListPrice","price":"130.00","priceCurrency":"EGP"},
                  {"@type":"UnitPriceSpecification","priceType":"https://schema.org/SalePrice","price":"99.00","priceCurrency":"EGP"}
                ],"availability":"http://schema.org/InStock"}
              ]}
            ]}
            """));

        var result = Parsed(html);

        Assert.Equal(99.00m, result.Price);
        Assert.Equal("EGP", result.Currency);
    }

    [Fact]
    public void A_price_specification_with_only_a_list_price_is_still_used_rather_than_nothing()
    {
        var html = Page(JsonLd("""
            {"@type":"Product","offers":{"@type":"Offer","priceSpecification":{"priceType":"https://schema.org/ListPrice","price":"130.00","priceCurrency":"EGP"}}}
            """));

        Assert.Equal(130.00m, Parsed(html).Price);
    }

    [Fact]
    public void Shopify_like_meta_tags_are_read_when_there_is_no_json_ld()
    {
        var html = Page(
            """
            <meta property="og:title" content="Lip Balm">
            <meta property="og:price:amount" content="1,299.00">
            <meta property="og:price:currency" content="EGP">
            <meta property="product:price:amount" content="1,299.00">
            <meta property="product:price:currency" content="EGP">
            """);

        Assert.Equal(new ParsedPrice(1299.00m, "EGP", "meta", "Lip Balm"), Parsed(html));
    }

    [Fact]
    public void Magento_like_microdata_reads_the_price_and_the_currency_of_the_same_offer()
    {
        var html = Page(
            "<title>Perfume | Shop</title>",
            """
            <div itemscope itemtype="http://schema.org/Product">
              <span itemprop="name">Perfume</span>
              <div itemprop="offers" itemscope itemtype="http://schema.org/Offer">
                <meta itemprop="priceCurrency" content="EGP">
                <span class="price" itemprop="price" content="450.00">EGP 450.00</span>
              </div>
            </div>
            """);

        Assert.Equal(new ParsedPrice(450.00m, "EGP", "microdata", "Perfume | Shop"), Parsed(html));
    }

    // ------------------------------------------------------------ amazon markup

    private const string AmazonPrice = """
        <div id="corePrice_feature_div">
          <span class="a-price a-text-price" data-a-size="b" data-a-strike="true"><span class="a-offscreen">EGP130.00</span><span aria-hidden="true">EGP130.00</span></span>
          <span class="a-price aok-align-center reinventPricePriceToPayMargin priceToPay" data-a-size="xl" data-a-color="base"><span class="a-offscreen"> </span><span aria-hidden="true"><span class="a-price-symbol">EGP</span><span class="a-price-whole">82<span class="a-price-decimal">.</span></span><span class="a-price-fraction">00</span></span></span>
        </div>
        """;

    [Fact]
    public void Amazon_markup_assembles_a_blank_offscreen_price_from_its_visible_parts_and_skips_the_list_price()
    {
        var html = Page("<title>Amazon.eg: Soap</title>", AmazonPrice);

        var result = Parsed(html, new Uri("https://www.amazon.eg/dp/B000"));

        Assert.Equal(new ParsedPrice(82.00m, "EGP", "markup", "Amazon.eg: Soap"), result);
    }

    [Fact]
    public void Amazon_markup_prefers_the_offscreen_text_when_it_is_filled_in()
    {
        var html = Page(
            "",
            """
            <span class="a-price priceToPay"><span class="a-offscreen">EGP82.50</span><span class="a-price-whole">99<span class="a-price-decimal">.</span></span><span class="a-price-fraction">00</span></span>
            """);

        var result = Parsed(html, new Uri("https://www.amazon.com/dp/B000"));

        Assert.Equal(82.50m, result.Price);
        Assert.Equal("EGP", result.Currency);
    }

    [Fact]
    public void Amazon_markup_never_reads_a_struck_through_price_even_when_it_is_the_only_one()
    {
        var html = Page(
            "",
            """
            <div id="corePrice_feature_div">
              <span class="a-price a-text-price" data-a-strike="true"><span class="a-offscreen">EGP130.00</span></span>
            </div>
            <div id="corePriceDisplay_desktop_feature_div">
              <span class="a-price a-text-price"><span class="a-offscreen">EGP140.00</span></span>
            </div>
            <span class="priceToPay"><span class="a-text-price"><span class="a-offscreen">EGP150.00</span></span></span>
            """);

        Assert.Null(PricePageParser.Parse(html, new Uri("https://www.amazon.eg/dp/B000")));
    }

    [Fact]
    public void Amazon_markup_falls_back_through_the_selectors_in_order()
    {
        var html = Page("", """<div id="corePrice_feature_div"><span class="a-price"><span class="a-offscreen">EGP75.00</span></span></div><span id="priceblock_ourprice">EGP60.00</span>""");

        Assert.Equal(75.00m, Parsed(html, new Uri("https://www.amazon.eg/dp/B000")).Price);

        var legacy = Page("", """<span id="priceblock_ourprice">EGP 60.00</span>""");
        Assert.Equal(60.00m, Parsed(legacy, new Uri("https://www.amazon.eg/dp/B000")).Price);
    }

    [Theory]
    [InlineData("https://shop.example/p/1")]
    [InlineData("https://amazon.evil.com/dp/B000")]
    [InlineData("https://notamazon.eg/dp/B000")]
    [InlineData("https://www.amazon.eg.evil.com/dp/B000")]
    public void Markup_is_not_read_on_hosts_that_are_not_amazon(string url)
    {
        var html = Page("", AmazonPrice);

        Assert.Null(PricePageParser.Parse(html, new Uri(url)));
    }

    [Theory]
    [InlineData("https://amazon.eg/dp/B000")]
    [InlineData("https://www.amazon.com/dp/B000")]
    [InlineData("https://www.amazon.co.uk/dp/B000")]
    [InlineData("https://www.amazon.com.au/dp/B000")]
    [InlineData("https://WWW.AMAZON.DE/dp/B000")]
    public void Markup_is_read_on_amazon_hosts(string url)
    {
        var html = Page("", AmazonPrice);

        Assert.Equal(82.00m, Parsed(html, new Uri(url)).Price);
    }

    // ------------------------------------------------------------ precedence

    [Fact]
    public void Json_ld_beats_meta_and_microdata()
    {
        var html = Page(
            """<meta property="product:price:amount" content="20">""" + JsonLd("""{"@type":"Product","offers":{"price":"10"}}"""),
            """<span itemprop="price" content="30"></span>""");

        var result = Parsed(html);

        Assert.Equal(10m, result.Price);
        Assert.Equal("json-ld", result.Strategy);
    }

    [Fact]
    public void Meta_beats_microdata_and_microdata_beats_markup()
    {
        var withMeta = Page(
            """<meta property="og:price:amount" content="20">""",
            """<span itemprop="price" content="30"></span>""" + AmazonPrice);
        var amazon = new Uri("https://www.amazon.eg/dp/B000");

        Assert.Equal(("meta", 20m), (Parsed(withMeta, amazon).Strategy, Parsed(withMeta, amazon).Price));

        var withMicrodata = Page("", """<span itemprop="price" content="30"></span>""" + AmazonPrice);

        Assert.Equal(("microdata", 30m), (Parsed(withMicrodata, amazon).Strategy, Parsed(withMicrodata, amazon).Price));
    }

    [Fact]
    public void A_later_strategy_runs_when_the_earlier_one_finds_no_valid_price()
    {
        var html = Page(
            """<meta property="product:price:amount" content="20.00">""" + JsonLd("""{"@type":"Product","offers":{"price":"0"}}"""));

        var result = Parsed(html);

        Assert.Equal(20.00m, result.Price);
        Assert.Equal("meta", result.Strategy);
    }

    // ------------------------------------------------------------ json-ld details

    [Fact]
    public void A_malformed_json_ld_block_is_skipped_in_favour_of_a_later_good_one()
    {
        var html = Page(
            JsonLd("""{"@type":"Product","offers":{"price":"10",}""")
            + JsonLd("{ not json at all")
            + JsonLd("""{"@type":"Product","offers":{"price":"25.50"}}"""));

        Assert.Equal(25.50m, Parsed(html).Price);
    }

    [Theory]
    [InlineData("Application/LD+JSON")]
    [InlineData("application/ld+json; charset=utf-8")]
    [InlineData("  application/ld+json ")]
    public void Json_ld_type_is_matched_case_insensitively_and_ignores_parameters(string type)
    {
        var html = Page(JsonLd("""{"@type":"Product","offers":{"price":"10"}}""", type));

        Assert.Equal("json-ld", Parsed(html).Strategy);
    }

    [Fact]
    public void Other_script_types_are_not_json_ld()
    {
        var html = Page(JsonLd("""{"@type":"Product","offers":{"price":"10"}}""", "application/json"));

        Assert.Null(PricePageParser.Parse(html, Shop));
    }

    [Theory]
    [InlineData("<!--\n{\"@type\":\"Product\",\"offers\":{\"price\":\"10\"}}\n-->")]
    [InlineData("//<![CDATA[\n{\"@type\":\"Product\",\"offers\":{\"price\":\"10\"}}\n//]]>")]
    [InlineData("\uFEFF  {\"@type\":\"Product\",\"offers\":{\"price\":\"10\"},}  ")]
    [InlineData("{/* note */\"@type\":\"Product\",// why\n\"offers\":{\"price\":\"10\"}}")]
    public void Json_ld_wrappers_trailing_commas_and_comments_are_tolerated(string block)
    {
        var html = Page(JsonLd(block));

        Assert.Equal(10m, Parsed(html).Price);
    }

    [Fact]
    public void Json_deeper_than_the_limit_does_not_throw_and_later_strategies_still_run()
    {
        var deep = new StringBuilder();
        deep.Append("""{"@type":"Product","offers":{"price":"10"},"x":""");
        for (var i = 0; i < 60; i++)
        {
            deep.Append("{\"a\":");
        }

        deep.Append('1');
        deep.Append('}', 60);
        deep.Append('}');
        var html = Page(JsonLd(deep.ToString()) + """<meta property="product:price:amount" content="42.00">""");

        var result = Parsed(html);

        Assert.Equal(42.00m, result.Price);
        Assert.Equal("meta", result.Strategy);
    }

    [Fact]
    public void A_json_ld_block_over_one_megabyte_is_skipped()
    {
        var padding = new string('x', 2 * 1024 * 1024);
        var html = Page(
            JsonLd($$$"""{"@type":"Product","description":"{{{padding}}}","offers":{"price":"10"}}""")
            + """<meta property="product:price:amount" content="20.00">""");

        var result = Parsed(html);

        Assert.Equal(("meta", 20.00m), (result.Strategy, result.Price));
    }

    [Fact]
    public void A_product_inside_an_item_list_is_a_listing_not_the_page_price()
    {
        var listing = Page(JsonLd("""
            {"@type":"ItemList","itemListElement":[
              {"@type":"ListItem","position":1,"item":{"@type":"Product","name":"A","offers":{"price":"10"}}},
              {"@type":"Product","name":"B","offers":{"price":"20"}}
            ]}
            """));

        Assert.Null(PricePageParser.Parse(listing, Shop));

        var product = Page(JsonLd("""
            {"@graph":[
              {"@type":"ItemList","itemListElement":[{"@type":"Product","name":"A","offers":{"price":"10"}}]},
              {"@type":"Product","name":"Main","offers":{"price":"99"}}
            ]}
            """));

        Assert.Equal(99m, Parsed(product).Price);
    }

    [Fact]
    public void Product_types_may_be_arrays_and_schema_prefixed()
    {
        var html = Page(JsonLd("""{"@type":["Thing","https://schema.org/Product"],"offers":{"price":"10"}}"""));
        Assert.Equal(10m, Parsed(html).Price);

        var plain = Page(JsonLd("""{"@type":"http://schema.org/IndividualProduct","offers":{"price":"11"}}"""));
        Assert.Equal(11m, Parsed(plain).Price);
    }

    [Fact]
    public void An_offer_with_price_zero_or_a_word_is_skipped_for_the_next_offer()
    {
        var html = Page(JsonLd("""
            {"@type":"Product","offers":[
              {"@type":"Offer","price":0},
              {"@type":"Offer","price":"free"},
              {"@type":"Offer","price":"","priceCurrency":"USD"},
              {"@type":"Offer","price":"50","priceCurrency":"EGP"}
            ]}
            """));

        var result = Parsed(html);

        Assert.Equal(50m, result.Price);
        Assert.Equal("EGP", result.Currency);
    }

    [Fact]
    public void A_product_without_a_valid_price_lets_the_next_product_win()
    {
        var html = Page(JsonLd("""
            [{"@type":"Product","name":"Free","offers":{"price":"0"}},
             {"@type":"Product","name":"Paid","offers":{"price":"15"}}]
            """));

        var result = Parsed(html);

        Assert.Equal(15m, result.Price);
        Assert.Equal("Paid", result.Title);
    }

    [Fact]
    public void A_product_without_a_price_does_not_borrow_the_price_of_a_product_nested_in_it()
    {
        // "Related" products carry offers of their own; reading one as this page's price would put a stranger's
        // price on the variant.
        var html = Page(JsonLd("""
            {"@type":"Product","name":"Sold out serum","offers":{"price":"0"},
             "isRelatedTo":[{"@type":"Product","name":"Other cream","offers":{"price":"48.00","priceCurrency":"EGP"}}]}
            """));

        Assert.Null(PricePageParser.Parse(html, Shop));
    }

    [Fact]
    public void An_out_of_stock_offer_is_used_only_when_every_priced_offer_is_unavailable()
    {
        var mixed = Page(JsonLd("""
            {"@type":"Product","offers":[
              {"price":"10","availability":"https://schema.org/OutOfStock"},
              {"price":"20","availability":"https://schema.org/SoldOut"},
              {"price":"30","availability":"https://schema.org/InStock"},
              {"price":"40"}
            ]}
            """));
        Assert.Equal(30m, Parsed(mixed).Price);

        var allGone = Page(JsonLd("""
            {"@type":"Product","offers":[
              {"price":"10","availability":"https://schema.org/Discontinued"},
              {"price":"20","availability":"https://schema.org/OutOfStock"}
            ]}
            """));
        Assert.Equal(10m, Parsed(allGone).Price);
    }

    [Fact]
    public void An_aggregate_offer_reports_its_low_price()
    {
        var html = Page(JsonLd("""
            {"@type":"Product","offers":{"@type":"AggregateOffer","lowPrice":"89.90","highPrice":"150","priceCurrency":"EGP","offerCount":3}}
            """));

        var result = Parsed(html);

        Assert.Equal(89.90m, result.Price);
        Assert.Equal("EGP", result.Currency);
    }

    [Fact]
    public void A_product_group_without_offers_of_its_own_uses_its_variants_in_order()
    {
        var html = Page(JsonLd("""
            {"@type":"ProductGroup","name":"Shade range","hasVariant":[
              {"@type":"Product","name":"Light"},
              {"@type":"Product","name":"Medium","offers":{"@type":"Offer","price":"210.00","priceCurrency":"EGP"}},
              {"@type":"Product","name":"Dark","offers":{"@type":"Offer","price":"190.00","priceCurrency":"EGP"}}
            ]}
            """));

        var result = Parsed(html);

        Assert.Equal(210.00m, result.Price);
        Assert.Equal("Shade range", result.Title);
    }

    [Fact]
    public void A_product_groups_own_offer_wins_over_its_variants()
    {
        var html = Page(JsonLd("""
            {"@type":"ProductGroup","offers":{"price":"100"},"hasVariant":[{"@type":"Product","offers":{"price":"50"}}]}
            """));

        Assert.Equal(100m, Parsed(html).Price);
    }

    [Theory]
    [InlineData("EURO")]
    [InlineData("€")]
    [InlineData("E1P")]
    [InlineData("")]
    [InlineData("EG")]
    public void A_currency_that_is_not_three_letters_is_reported_as_none(string currency)
    {
        var html = Page(JsonLd($$$"""{"@type":"Product","offers":{"price":"10","priceCurrency":"{{{currency}}}"}}"""));

        var result = Parsed(html);

        Assert.Equal(10m, result.Price);
        Assert.Null(result.Currency);
    }

    [Fact]
    public void A_currency_code_is_trimmed_and_upper_cased()
    {
        var html = Page(JsonLd("""{"@type":"Product","offers":{"price":"10","priceCurrency":" egp "}}"""));

        Assert.Equal("EGP", Parsed(html).Currency);
    }

    [Fact]
    public void Currency_comes_from_the_price_specification_when_the_offer_has_none()
    {
        var html = Page(JsonLd("""{"@type":"Product","offers":{"price":"10","priceSpecification":{"priceCurrency":"USD"}}}"""));

        Assert.Equal("USD", Parsed(html).Currency);
    }

    // ------------------------------------------------------------ meta details

    [Theory]
    [InlineData("100", "80", 80)]
    [InlineData("100", "100", 100)]
    [InlineData("100", "120", 100)]
    [InlineData("100", "0", 100)]
    [InlineData("100", "free", 100)]
    public void A_sale_price_wins_only_when_valid_and_not_above_the_regular_price(string regular, string sale, int expected)
    {
        var html = Page($"""
            <meta property="product:price:amount" content="{regular}">
            <meta property="product:sale_price:amount" content="{sale}">
            """);

        Assert.Equal(expected, Parsed(html).Price);
    }

    [Fact]
    public void A_sale_price_alone_is_used_and_uses_the_other_familys_currency_when_it_has_none()
    {
        var html = Page("""
            <meta property="og:sale_price:amount" content="75.50">
            <meta property="product:price:currency" content="egp">
            """);

        var result = Parsed(html);

        Assert.Equal(75.50m, result.Price);
        Assert.Equal("EGP", result.Currency);
    }

    [Fact]
    public void Meta_tags_named_with_the_name_attribute_are_read_too()
    {
        var html = Page("""<meta name="product:price:amount" content="12,50"><meta name="product:price:currency" content="EUR">""");

        var result = Parsed(html);

        Assert.Equal(12.5m, result.Price);
        Assert.Equal("EUR", result.Currency);
    }

    // ------------------------------------------------------------ microdata details

    [Fact]
    public void Microdata_prefers_a_price_inside_an_offer_over_an_earlier_one_elsewhere()
    {
        var html = Page(
            "",
            """
            <div class="related"><span itemprop="price" content="5.00"></span></div>
            <div itemprop="offers" itemscope itemtype="https://schema.org/Offer">
              <span itemprop="price">EGP 82.00</span><span itemprop="priceCurrency">egp</span>
            </div>
            """);

        var result = Parsed(html);

        Assert.Equal(82.00m, result.Price);
        Assert.Equal("EGP", result.Currency);
    }

    [Fact]
    public void Microdata_reads_content_then_value_then_text()
    {
        Assert.Equal(1.00m, Parsed(Page("", """<span itemprop="price" content="1.00" value="2.00">3.00</span>""")).Price);
        Assert.Equal(2.00m, Parsed(Page("", """<data itemprop="price" value="2.00">3.00</data>""")).Price);
        Assert.Equal(3.00m, Parsed(Page("", """<span itemprop="price">3.00</span>""")).Price);
    }

    [Fact]
    public void Microdata_without_an_offer_scope_takes_the_currency_from_the_text()
    {
        var html = Page("", """<span itemprop="price">82.00 EGP</span>""");

        var result = Parsed(html);

        Assert.Equal(("microdata", 82.00m, "EGP"), (result.Strategy, result.Price, result.Currency));
    }

    // ------------------------------------------------------------ nothing to find

    [Fact]
    public void Null_and_empty_html_yield_nothing()
    {
        Assert.Null(PricePageParser.Parse(null!, Shop));
        Assert.Null(PricePageParser.Parse(string.Empty, Shop));
    }

    [Fact]
    public void Html_over_sixteen_megabytes_is_refused_even_when_it_holds_a_price()
    {
        var tag = """<meta property="product:price:amount" content="5">""";
        var html = tag + new string(' ', 16 * 1024 * 1024);

        Assert.Null(PricePageParser.Parse(html, Shop));
        Assert.NotNull(PricePageParser.Parse(tag, Shop));
    }

    [Theory]
    [InlineData("<html><body><p></p></body></html>")]
    [InlineData("<html><head><title>Just a moment...</title></head><body><h1>Checking your browser before accessing the site.</h1><p>Ray ID: 8a1b2c</p></body></html>")]
    [InlineData("<html><body><p>Price on request. Call 0123456789.</p></body></html>")]
    [InlineData("<<<>>> <meta <script type=\"application/ld+json\">")]
    [InlineData("just text, no markup at all")]
    public void Pages_that_show_no_price_yield_nothing(string html)
    {
        Assert.Null(PricePageParser.Parse(html, Shop));
    }

    // ------------------------------------------------------------ titles

    [Fact]
    public void The_title_falls_back_from_the_product_name_to_og_title_to_the_title_tag()
    {
        var jsonLdUnnamed = Page(
            """<meta property="og:title" content="From OG"><title>From title tag</title>""" + JsonLd("""{"@type":"Product","offers":{"price":"10"}}"""));
        Assert.Equal("From OG", Parsed(jsonLdUnnamed).Title);

        var onlyTitleTag = Page("<title>From title tag</title>" + JsonLd("""{"@type":"Product","name":42,"offers":{"price":"10"}}"""));
        Assert.Equal("From title tag", Parsed(onlyTitleTag).Title);

        var none = Page(JsonLd("""{"@type":"Product","name":"   ","offers":{"price":"10"}}"""));
        Assert.Null(Parsed(none).Title);
    }

    [Fact]
    public void The_title_is_one_clean_line()
    {
        var html = Page(JsonLd("{\"@type\":\"Product\",\"name\":\"  Rose\\n\\t Water \\u0000\\u0007 Toner\\r\\n 200 ml  \",\"offers\":{\"price\":\"10\"}}"));

        Assert.Equal("Rose Water Toner 200 ml", Parsed(html).Title);
    }

    [Fact]
    public void The_title_is_cut_to_two_hundred_characters_without_trailing_space_or_a_broken_pair()
    {
        var longName = new string('a', 199) + " " + new string('b', 50);
        var cut = Parsed(Page(JsonLd($$$"""{"@type":"Product","name":"{{{longName}}}","offers":{"price":"10"}}""")));
        Assert.Equal(new string('a', 199), cut.Title);

        var exact = Parsed(Page(JsonLd($$$"""{"@type":"Product","name":"{{{new string('c', 500)}}}","offers":{"price":"10"}}""")));
        Assert.Equal(200, exact.Title!.Length);

        // The 200th UTF-16 unit would be half of the emoji-like surrogate pair.
        var pair = new string('d', 199) + "\\ud83d\\ude00";
        var paired = Parsed(Page(JsonLd($$$"""{"@type":"Product","name":"{{{pair}}}","offers":{"price":"10"}}""")));
        Assert.Equal(new string('d', 199), paired.Title);
    }
}
