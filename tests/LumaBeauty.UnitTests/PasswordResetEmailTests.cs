using System.Text.RegularExpressions;
using System.Web;
using LumaBeauty.Application.Auth;

namespace LumaBeauty.UnitTests;

public sealed class PasswordResetEmailTests
{
    private const string Link = "https://shop.example.test/#reset-password?token=abc";

    private static readonly Regex ArabicLetters = new(@"\p{IsArabic}", RegexOptions.Compiled);

    [Fact]
    public void Arabic_is_used_for_ar_and_English_for_anything_else()
    {
        var arabic = PasswordResetEmail.Build("sara@example.com", "Sara", Link, 60, "ar");
        var english = PasswordResetEmail.Build("sara@example.com", "Sara", Link, 60, "en");
        var unknown = PasswordResetEmail.Build("sara@example.com", "Sara", Link, 60, "fr");
        var missing = PasswordResetEmail.Build("sara@example.com", "Sara", Link, 60, null);

        Assert.Matches(ArabicLetters, arabic.Subject);
        Assert.Contains("dir=\"rtl\"", arabic.HtmlBody);
        Assert.Matches(ArabicLetters, arabic.TextBody);

        foreach (var message in new[] { english, unknown, missing })
        {
            Assert.DoesNotMatch(ArabicLetters, message.Subject);
            Assert.DoesNotMatch(ArabicLetters, message.HtmlBody);
            Assert.Contains("dir=\"ltr\"", message.HtmlBody);
        }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public void The_link_and_the_lifetime_reach_both_bodies(string language)
    {
        var message = PasswordResetEmail.Build("sara@example.com", "Sara", Link, 45, language);

        Assert.Equal("sara@example.com", message.ToAddress);
        Assert.Contains(Link, message.TextBody);
        Assert.Contains($"href=\"{Link}\"", message.HtmlBody);
        Assert.Contains("45", message.TextBody);
        Assert.Contains("45", message.HtmlBody);
    }

    [Fact]
    public void A_name_with_markup_cannot_put_markup_into_the_mail()
    {
        const string hostile = "<img src=x onerror=alert(1)> & \"Sara\"";

        var message = PasswordResetEmail.Build("sara@example.com", hostile, Link, 60, "en");

        Assert.DoesNotContain("<img", message.HtmlBody);
        Assert.Contains("&lt;img src=x onerror=alert(1)&gt; &amp; &quot;Sara&quot;", message.HtmlBody);
        Assert.Contains(hostile, message.TextBody); // plain text has no markup to inject into
    }

    [Fact]
    public void A_link_with_ampersands_stays_valid_inside_the_html_attribute()
    {
        var link = "https://shop.example.test/#reset-password?email=a%40b.co&token=t1";

        var message = PasswordResetEmail.Build("a@b.co", "Sara", link, 60, "en");

        Assert.Contains("href=\"https://shop.example.test/#reset-password?email=a%40b.co&amp;token=t1\"", message.HtmlBody);
        Assert.Contains(link, message.TextBody);
    }

    [Fact]
    public void The_link_keeps_email_and_token_in_the_fragment_and_survives_every_character_of_a_token()
    {
        // The data-protection token is base64: it contains + / and =, which a query string would change or drop.
        const string email = "o'brien+shop@example.com";
        const string token = "CfDJ8N+v3x/Zq0=+/aB==";
        var settings = new PasswordResetSettings("https://shop.example.test/", 60);

        var link = settings.BuildLink(email, token);

        var hash = link.IndexOf('#');
        Assert.StartsWith("https://shop.example.test/#reset-password?", link);
        Assert.DoesNotContain("token", link[..hash]); // nothing a server or a Referer header could see
        var parsed = HttpUtility.ParseQueryString(link[(link.IndexOf('?') + 1)..]);
        Assert.Equal(email, parsed["email"]);
        Assert.Equal(token, parsed["token"]);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("shop.example.test", false)]
    [InlineData("localhost:5173", false)]
    [InlineData("ftp://shop.example.test", false)]
    [InlineData("https://shop.example.test", true)]
    [InlineData("http://localhost:5173", true)]
    public void A_link_base_is_usable_only_as_an_absolute_web_address(string? value, bool usable)
    {
        Assert.Equal(usable, new PasswordResetSettings(value, 60).HasLinkBase);
    }
}
