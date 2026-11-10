using System.Net;
using System.Text.RegularExpressions;
using System.Web;
using LumaBeauty.Application.Administration;
using Microsoft.Extensions.DependencyInjection;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// Password recovery: the emailed link sets a new password once and ends the account's sessions, and no answer of
/// either endpoint depends on whether an address has an account.
/// </summary>
public sealed class PasswordResetTests : CustomerTestBase
{
    private const string OldPassword = "TestPass!123";
    private const string NewPassword = "A-New-Pass-456";

    private static readonly Regex LinkInText = new(
        Regex.Escape(LumaBeautyApiFixture.ResetLinkBase) + @"/#reset-password\?(\S+)", RegexOptions.Compiled);

    public PasswordResetTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private static string NewEmail(string prefix) => $"{prefix}-{Guid.NewGuid():N}@example.com";

    private async Task<HttpResponseMessage> RequestResetAsync(string email, string? language = "en")
    {
        var session = NewSession();
        await session.RefreshCsrfAsync();
        return await session.SendAsync(HttpMethod.Post, "/api/v1/auth/forgot-password", new { email, language });
    }

    private async Task<HttpResponseMessage> ResetAsync(string email, string? token, string newPassword)
    {
        var session = NewSession();
        await session.RefreshCsrfAsync();
        return await session.SendAsync(HttpMethod.Post, "/api/v1/auth/reset-password", new { email, token, newPassword });
    }

    /// <summary>The email and token in the one link the address was sent, read the way the storefront reads it.</summary>
    private (string Email, string Token) LinkSentTo(string address)
    {
        var message = Assert.Single(Fixture.Emails.SentTo(address));
        var match = LinkInText.Match(message.TextBody);
        Assert.True(match.Success, "The mail carries no reset link.");

        var query = HttpUtility.ParseQueryString(match.Groups[1].Value);
        return (query["email"]!, query["token"]!);
    }

    private async Task<bool> CanSignInAsync(string email, string password)
    {
        var session = NewSession();
        await session.RefreshCsrfAsync();
        var response = await session.SendAsync(HttpMethod.Post, "/api/v1/auth/login", new { email, password });
        return response.StatusCode == HttpStatusCode.OK;
    }

    private async Task BlockAsync(string customerId)
    {
        using var scope = Fixture.Services.CreateScope();
        var blocked = await scope.ServiceProvider.GetRequiredService<ICustomerAccountAdmin>().BlockAsync(customerId);
        Assert.True(blocked.IsSuccess);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_emailed_link_sets_the_new_password_and_ends_every_open_session(bool admin)
    {
        var (_, email, _) = await CreateUserAsync(NewEmail("reset"), OldPassword, admin);
        var signedIn = NewSession();
        await signedIn.LoginAsync(email, OldPassword);

        var request = await RequestResetAsync(email);

        Assert.Equal(HttpStatusCode.NoContent, request.StatusCode);
        var link = LinkSentTo(email);
        Assert.Equal(email, link.Email);

        var reset = await ResetAsync(link.Email, link.Token, NewPassword);

        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        Assert.True(await CanSignInAsync(email, NewPassword));
        Assert.False(await CanSignInAsync(email, OldPassword));

        // The session that was open before the reset is over: the security stamp changed with the password.
        Assert.Equal(HttpStatusCode.Unauthorized, (await signedIn.Client.GetAsync("/api/v1/auth/me")).StatusCode);

        // Neither the live token nor the password ever reaches a log.
        Assert.DoesNotContain(link.Token, Fixture.Logs.Text);
        Assert.DoesNotContain(NewPassword, Fixture.Logs.Text);
    }

    [Fact]
    public async Task An_unknown_address_gets_the_identical_answer_and_no_mail()
    {
        var (_, known, _) = await CreateUserAsync(NewEmail("known"));
        var unknown = NewEmail("nobody");

        var forKnown = await RequestResetAsync(known);
        var forUnknown = await RequestResetAsync(unknown);

        Assert.Equal(HttpStatusCode.NoContent, forKnown.StatusCode);
        Assert.Equal(forKnown.StatusCode, forUnknown.StatusCode);
        Assert.Equal(await forKnown.Content.ReadAsStringAsync(), await forUnknown.Content.ReadAsStringAsync());
        Assert.Single(Fixture.Emails.SentTo(known));
        Assert.Empty(Fixture.Emails.SentTo(unknown));
    }

    [Fact]
    public async Task A_second_request_inside_the_cooldown_sends_no_second_mail_and_answers_the_same()
    {
        var (_, email, _) = await CreateUserAsync(NewEmail("twice"));

        var first = await RequestResetAsync(email);
        var second = await RequestResetAsync(email);

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);
        Assert.Single(Fixture.Emails.SentTo(email));
    }

    [Fact]
    public async Task A_blocked_account_gets_no_mail_and_a_link_issued_before_the_block_stops_working()
    {
        var (blockedId, blockedEmail, _) = await CreateUserAsync(NewEmail("blocked"));
        var (laterId, laterEmail, _) = await CreateUserAsync(NewEmail("later"));
        await BlockAsync(blockedId);

        Assert.Equal(HttpStatusCode.NoContent, (await RequestResetAsync(blockedEmail)).StatusCode);
        Assert.Empty(Fixture.Emails.SentTo(blockedEmail));

        await RequestResetAsync(laterEmail);
        var link = LinkSentTo(laterEmail);
        await BlockAsync(laterId);

        var reset = await ResetAsync(link.Email, link.Token, NewPassword);

        Assert.Equal(HttpStatusCode.BadRequest, reset.StatusCode);
        Assert.Equal("InvalidResetToken", await ErrorCodeOfAsync(reset));
        Assert.False(await CanSignInAsync(laterEmail, NewPassword));
    }

    [Fact]
    public async Task A_link_works_once_and_every_bad_token_gets_the_same_answer()
    {
        var (_, email, _) = await CreateUserAsync(NewEmail("once"));
        await RequestResetAsync(email);
        var link = LinkSentTo(email);

        // A password that is too short is refused, and the link is still good afterwards.
        var weak = await ResetAsync(email, link.Token, "short");
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);
        Assert.Equal("ValidationFailed", await ErrorCodeOfAsync(weak));
        Assert.Equal(HttpStatusCode.NoContent, (await ResetAsync(email, link.Token, NewPassword)).StatusCode);

        var reused = await ResetAsync(email, link.Token, "Another-Pass-789");
        var garbage = await ResetAsync(email, "not-a-token", "Another-Pass-789");
        var missing = await ResetAsync(email, null, "Another-Pass-789");
        var stranger = await ResetAsync(NewEmail("nobody"), link.Token, "Another-Pass-789");

        var answers = new List<string>();
        foreach (var response in new[] { reused, garbage, missing, stranger })
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var problem = await ApiSession.ReadJsonAsync(response);
            Assert.Equal("InvalidResetToken", problem["errorCode"]!.GetValue<string>());
            answers.Add(problem["detail"]!.GetValue<string>());
        }

        Assert.Single(answers.Distinct());
        Assert.True(await CanSignInAsync(email, NewPassword)); // none of the refused attempts changed the password
    }

    [Fact]
    public async Task A_reset_lifts_the_automatic_lockout()
    {
        var (_, email, _) = await CreateUserAsync(NewEmail("locked"));
        var guesser = NewSession();
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            await guesser.RefreshCsrfAsync();
            await guesser.SendAsync(HttpMethod.Post, "/api/v1/auth/login", new { email, password = "NotThePassword1" });
        }

        Assert.False(await CanSignInAsync(email, OldPassword)); // locked out, even with the right password

        await RequestResetAsync(email);
        var link = LinkSentTo(email);
        Assert.Equal(HttpStatusCode.NoContent, (await ResetAsync(email, link.Token, NewPassword)).StatusCode);

        Assert.True(await CanSignInAsync(email, NewPassword));
    }

    [Fact]
    public async Task Without_mail_every_request_is_refused_the_same_way_whatever_the_address()
    {
        var (_, known, _) = await CreateUserAsync(NewEmail("nomail"));
        Fixture.Emails.IsConfigured = false;

        try
        {
            foreach (var email in new[] { known, NewEmail("nobody") })
            {
                var response = await RequestResetAsync(email);

                Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
                Assert.Equal("EmailUnavailable", await ErrorCodeOfAsync(response));
            }

            Assert.Empty(Fixture.Emails.SentTo(known));
        }
        finally
        {
            Fixture.Emails.IsConfigured = true;
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-an-email")]
    public async Task A_malformed_address_is_a_validation_error_and_sends_nothing(string email)
    {
        var response = await RequestResetAsync(email);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("ValidationFailed", await ErrorCodeOfAsync(response));
        Assert.Empty(Fixture.Emails.SentTo(email));
    }
}
