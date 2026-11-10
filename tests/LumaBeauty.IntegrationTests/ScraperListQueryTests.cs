using LumaBeauty.Api.Areas.Admin.Models.Scraper;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// Every form of the price scraper list carries the list it came from in one hidden field so the administrator returns
/// to the same page. The field is user-controlled: a forged one may show another page of this list and do nothing else.
/// </summary>
public sealed class ScraperListQueryTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_missing_field_is_the_plain_list(string? text)
    {
        var query = ScraperListQuery.FromReturn(text);

        Assert.Empty(query.ToRouteValues());
        Assert.Equal(("all", "product", 1), (query.StateOrDefault, query.SortOrDefault, query.Page));
    }

    [Fact]
    public void A_list_survives_the_round_trip_through_the_field_including_awkward_search_text()
    {
        var original = new ScraperListQuery { Search = "serum a&b=c %20 d", State = "cheaper", Sort = "gap", Page = 3 };

        var back = ScraperListQuery.FromReturn(original.ToReturn());

        Assert.Equal("serum a&b=c %20 d", back.Search);
        Assert.Equal(("cheaper", "gap", 3), (back.StateOrDefault, back.SortOrDefault, back.Page));
        Assert.Equal(original.ToReturn(), back.ToReturn());
    }

    [Theory]
    [InlineData("page=-5")]
    [InlineData("page=0")]
    [InlineData("page=abc")]
    [InlineData("page=99999999999999999999")]
    [InlineData("page=1.5")]
    [InlineData("page=%00")]
    public void A_page_that_is_not_a_page_number_is_the_first_page(string text) =>
        Assert.Equal(1, ScraperListQuery.FromReturn(text).Page);

    [Fact]
    public void A_huge_page_number_is_held_to_the_highest_page_a_list_answers_for()
    {
        Assert.Equal(100_000, ScraperListQuery.FromReturn("page=2000000000").Page);
    }

    [Theory]
    [InlineData("state=<script>alert(1)</script>")]
    [InlineData("state=cheaper;drop table")]
    [InlineData("state=ALL")]
    [InlineData("state=")]
    public void Only_a_known_filter_value_is_kept(string text)
    {
        var query = ScraperListQuery.FromReturn(text);

        Assert.Equal("all", query.StateOrDefault);
        Assert.False(query.ToRouteValues().ContainsKey("state"));
    }

    [Theory]
    [InlineData("sort=name; drop")]
    [InlineData("sort=GAP")]
    public void Only_a_known_sort_is_kept(string text)
    {
        var query = ScraperListQuery.FromReturn(text);

        Assert.Equal("product", query.SortOrDefault);
        Assert.False(query.ToRouteValues().ContainsKey("sort"));
    }

    [Fact]
    public void A_field_that_is_far_too_long_is_ignored_whole_and_a_leading_question_mark_is_forgiven()
    {
        Assert.Empty(ScraperListQuery.FromReturn("search=" + new string('a', 500)).ToRouteValues());
        Assert.Equal("cheaper", ScraperListQuery.FromReturn("?state=cheaper").StateOrDefault);
    }

    [Fact]
    public void Nothing_in_the_field_can_name_an_address()
    {
        // The list is only ever redirected to by action name with these four values; an address in any of them is just text.
        var query = ScraperListQuery.FromReturn("search=https://evil.example/&state=https://evil.example/&sort=//evil.example&page=https://evil.example/");

        var values = query.ToRouteValues();

        Assert.Equal(new[] { "search" }, values.Keys.ToArray());
        Assert.Equal("https://evil.example/", values["search"]);
    }
}
