using System.Net;
using System.Text.Json.Nodes;

namespace LumaBeauty.IntegrationTests;

/// <summary>A-22: credential failures reveal nothing about the account; five failures lock it.</summary>
public sealed class AccountLoginTests : CustomerTestBase
{
    private const string Password = "TestPass!123";

    public AccountLoginTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private static async Task<HttpResponseMessage> TryLoginAsync(ApiSession session, string email, string password)
    {
        await session.RefreshCsrfAsync();
        return await session.SendAsync(HttpMethod.Post, "/api/v1/auth/login", new { email, password });
    }

    private static bool IssuedAuthCookie(ApiSession session) =>
        session.SetCookieValues.Any(cookie =>
            cookie.StartsWith("luma_auth=", StringComparison.Ordinal)
            && !cookie.StartsWith("luma_auth=;", StringComparison.Ordinal));

    /// <summary>The problem document without the per-request trace id.</summary>
    private static async Task<string> StableProblemAsync(HttpResponseMessage response)
    {
        var problem = (await ApiSession.ReadJsonAsync(response)).AsObject();
        problem.Remove("traceId");
        return problem.ToJsonString();
    }

    [Fact]
    public async Task Unknown_email_gets_the_identical_response_as_a_wrong_password()
    {
        var (_, email, _) = await CreateUserAsync($"known-{Guid.NewGuid():N}@example.com");
        var wrongPassword = NewSession();
        var unknownEmail = NewSession();

        var wrong = await TryLoginAsync(wrongPassword, email, "NotThePassword1");
        var unknown = await TryLoginAsync(unknownEmail, $"nobody-{Guid.NewGuid():N}@example.com", "NotThePassword1");

        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(wrong.StatusCode, unknown.StatusCode);
        Assert.Equal(wrong.Content.Headers.ContentType?.MediaType, unknown.Content.Headers.ContentType?.MediaType);

        var wrongProblem = await StableProblemAsync(wrong);
        var unknownProblem = await StableProblemAsync(unknown);
        Assert.Equal(wrongProblem, unknownProblem);

        var parsed = JsonNode.Parse(wrongProblem)!;
        Assert.Equal("NotAuthenticated", parsed["errorCode"]!.GetValue<string>());
        Assert.Equal("Invalid email or password", parsed["detail"]!.GetValue<string>());
        Assert.False(IssuedAuthCookie(wrongPassword));
        Assert.False(IssuedAuthCookie(unknownEmail));
    }

    [Fact]
    public async Task Five_failed_attempts_lock_the_account_and_reject_even_the_correct_password()
    {
        var (_, email, _) = await CreateUserAsync($"lock-{Guid.NewGuid():N}@example.com");
        var (_, bystanderEmail, _) = await CreateUserAsync($"bystander-{Guid.NewGuid():N}@example.com");
        var session = NewSession();

        for (var attempt = 1; attempt <= 5; attempt++)
        {
            var failure = await TryLoginAsync(session, email, "NotThePassword1");
            Assert.Equal(HttpStatusCode.Unauthorized, failure.StatusCode);
            Assert.Equal("NotAuthenticated", await ErrorCodeOfAsync(failure));
        }

        var locked = await TryLoginAsync(session, email, Password);

        Assert.Equal(HttpStatusCode.Locked, locked.StatusCode);
        var problem = await ApiSession.ReadJsonAsync(locked);
        Assert.Equal("LockedOut", problem["errorCode"]!.GetValue<string>());
        Assert.Equal("Too many failed attempts. Try again in 15 minutes.", problem["detail"]!.GetValue<string>());
        Assert.False(IssuedAuthCookie(session));

        var me = await session.Client.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);

        // A wrong password while locked stays locked (it does not fall back to the generic 401).
        var stillLocked = await TryLoginAsync(session, email, "NotThePassword1");
        Assert.Equal(HttpStatusCode.Locked, stillLocked.StatusCode);

        // Lockout is per account.
        var other = NewSession();
        var bystander = await TryLoginAsync(other, bystanderEmail, Password);
        Assert.Equal(HttpStatusCode.OK, bystander.StatusCode);
    }

    [Fact]
    public async Task Four_failures_followed_by_a_success_do_not_lock_and_reset_the_counter()
    {
        var (_, email, _) = await CreateUserAsync($"reset-{Guid.NewGuid():N}@example.com");
        var session = NewSession();

        for (var attempt = 1; attempt <= 4; attempt++)
        {
            Assert.Equal(
                HttpStatusCode.Unauthorized,
                (await TryLoginAsync(session, email, "NotThePassword1")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await TryLoginAsync(session, email, Password)).StatusCode);

        // Four more failures after the reset still do not lock: the earlier four no longer count.
        for (var attempt = 1; attempt <= 4; attempt++)
        {
            Assert.Equal(
                HttpStatusCode.Unauthorized,
                (await TryLoginAsync(session, email, "NotThePassword1")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await TryLoginAsync(session, email, Password)).StatusCode);
    }

    [Theory]
    [InlineData("", "TestPass!123")]
    [InlineData("someone@example.com", "")]
    public async Task Login_without_email_or_password_is_a_validation_error_not_a_credential_failure(
        string email, string password)
    {
        var session = NewSession();

        var response = await TryLoginAsync(session, email, password);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("ValidationFailed", await ErrorCodeOfAsync(response));
        Assert.False(IssuedAuthCookie(session));
    }
}
