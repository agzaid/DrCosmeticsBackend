using LumaBeauty.Application.Administration;

namespace LumaBeauty.UnitTests;

/// <summary>
/// The address of a competitor's page is typed by an administrator and later fetched by this server, so what is kept
/// must be a plain public web address and nothing that could aim the server at its own network.
/// </summary>
public sealed class CompetitorUrlTests
{
    private static string Problem(string? text)
    {
        Assert.False(CompetitorUrl.TryParse(text, out var uri, out var problem), $"'{text}' should have been refused");
        Assert.Null(uri);
        Assert.NotEmpty(problem);
        return problem;
    }

    [Theory]
    [InlineData("https://shop.example/p/1", "https://shop.example/p/1")]
    [InlineData("  https://SHOP.example/Soft-Cream/p/1?x=1&y=2#reviews  ", "https://shop.example/Soft-Cream/p/1?x=1&y=2")]
    [InlineData("http://shop.example", "http://shop.example/")]
    [InlineData("https://shop.example:443/p", "https://shop.example/p")]
    [InlineData("http://shop.example:80/p", "http://shop.example/p")]
    [InlineData("https://shop.example:80/p", "https://shop.example:80/p")]
    [InlineData("https://www.carrefouregypt.com/mafegy/en/nivea-soft-cream-200m/p/23289", "https://www.carrefouregypt.com/mafegy/en/nivea-soft-cream-200m/p/23289")]
    [InlineData("https://8.8.8.8/p", "https://8.8.8.8/p")]
    [InlineData("https://[2606:4700:4700::1111]/p", "https://[2606:4700:4700::1111]/p")]
    public void A_public_web_address_is_accepted_and_kept_without_fragment_or_credentials(string input, string expected)
    {
        Assert.True(CompetitorUrl.TryParse(input, out var uri, out var problem), problem);
        Assert.Equal(expected, uri!.AbsoluteUri);
    }

    [Fact]
    public void The_longest_address_is_two_thousand_characters()
    {
        var prefix = "https://shop.example/";

        Assert.True(CompetitorUrl.TryParse(prefix + new string('a', 2000 - prefix.Length), out _, out _));
        Assert.Contains("2000", Problem(prefix + new string('a', 2001 - prefix.Length)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_address_is_not_an_address(string? text) => Assert.Contains("Enter the address", Problem(text));

    [Theory]
    [InlineData("shop.example/p/1", "full web address")]
    [InlineData("/p/1", "full web address")]
    [InlineData("ftp://shop.example/p/1", "Only http and https")]
    [InlineData("file:///etc/passwd", "Only http and https")]
    [InlineData("javascript:alert(1)", "Only http and https")]
    [InlineData("data:text/html,<b>x</b>", "Only http and https")]
    [InlineData("https://admin:secret@shop.example/p", "user name or password")]
    [InlineData("https://admin@shop.example/p", "user name or password")]
    public void Only_a_full_http_or_https_address_without_credentials_is_accepted(string text, string expected) =>
        Assert.Contains(expected, Problem(text));

    [Theory]
    [InlineData("http://127.0.0.1/")]
    [InlineData("http://127.1/")]
    [InlineData("http://0/")]
    [InlineData("http://2130706433/")]            // 127.0.0.1 as one number
    [InlineData("http://0x7f000001/")]            // ... in hex
    [InlineData("http://0x7f.0.0.1/")]
    [InlineData("http://017700000001/")]          // ... in octal
    [InlineData("http://10.1.2.3/admin")]
    [InlineData("http://172.16.0.9/")]
    [InlineData("http://192.168.1.1/")]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    [InlineData("http://100.64.0.1/")]
    [InlineData("http://[::1]/")]
    [InlineData("http://[::ffff:127.0.0.1]/")]
    [InlineData("http://[::ffff:10.0.0.1]/")]
    [InlineData("http://[fe80::1]/")]
    [InlineData("http://[fd00::1]/")]
    public void An_address_that_is_an_internal_ip_in_any_notation_is_refused(string text) =>
        Assert.Contains("private or internal network", Problem(text));

    [Theory]
    [InlineData("http://localhost/")]
    [InlineData("http://LOCALHOST:80/")]
    [InlineData("http://printer/")]
    [InlineData("http://intranet/p")]
    [InlineData("http://app.localhost/")]
    [InlineData("http://printer.local/")]
    [InlineData("http://metadata.google.internal/computeMetadata/v1/")]
    [InlineData("http://nas.lan/")]
    [InlineData("http://router.home/")]
    [InlineData("http://wiki.corp/")]
    public void A_local_or_internal_name_is_refused_before_anything_is_looked_up(string text) =>
        Assert.Contains("not a local or internal name", Problem(text));

    [Theory]
    [InlineData("https://shop.example:8443/p")]
    [InlineData("http://shop.example:8080/")]
    [InlineData("http://shop.example:22/")]
    [InlineData("https://shop.example:0/")]
    public void Only_the_webs_own_ports_are_checked(string text) =>
        Assert.Contains("standard web ports", Problem(text));
}
