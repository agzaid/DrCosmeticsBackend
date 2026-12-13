using System.Net;
using System.Text.Json.Nodes;
using LumaBeauty.Application.Chatbot;
using LumaBeauty.Domain.Chat;
using LumaBeauty.IntegrationTests.Infrastructure;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// The assistant's door: what the storefront is told, who may start a session and with what answers, the cookie that carries
/// it, and the two ways a visitor ends it (letting it expire, or asking for their data to be deleted).
/// </summary>
public sealed class ChatSessionTests : ChatTestBase
{
    public ChatSessionTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private async Task<JsonNode> ConfigAsync()
    {
        var response = await NewSession().Client.GetAsync("/api/v1/chat/config");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ApiSession.ReadJsonAsync(response);
    }

    private async Task<int> SessionsWithHashAsync(string hash) =>
        await ScalarAsync<int>("SELECT COUNT(*) FROM chat.Sessions WHERE SecretHash = @hash", ("@hash", hash));

    private Task<string> BandOfAsync(string hash) =>
        ScalarAsync<string>("SELECT BudgetBand FROM chat.Sessions WHERE SecretHash = @hash", ("@hash", hash));

    private Task<decimal?> BudgetOfAsync(string hash) =>
        ScalarAsync<decimal?>("SELECT BudgetMaxEgp FROM chat.Sessions WHERE SecretHash = @hash", ("@hash", hash));

    /// <summary>Starts a session and returns the response, the raw cookie and the secret's hash.</summary>
    private async Task<(HttpResponseMessage Response, string Cookie, string Hash)> StartAsync(
        ApiSession visitor, object body)
    {
        var response = await visitor.SendAsync(HttpMethod.Post, "/api/v1/chat/session", body);
        var cookie = ChatCookieValue(visitor) ?? string.Empty;
        return (response, cookie, ChatSessionSecret.Hash(cookie));
    }

    [Fact]
    public async Task The_storefront_is_told_the_assistant_is_off_until_a_usable_choice_is_saved()
    {
        await SetChatbotAsync(enabled: false);
        var off = await ConfigAsync();
        Assert.False(off["enabled"]!.GetValue<bool>());
        Assert.Equal(ChatBudgetRanges.MinAmountEgp, off["minBudgetEgp"]!.GetValue<decimal>());
        Assert.Equal("under_200", off["budgetRanges"]![0]!["code"]!.GetValue<string>());

        await SetChatbotAsync(enabled: true);
        Assert.True((await ConfigAsync())["enabled"]!.GetValue<bool>());

        // Switched on, but the provider it names is not configured: not usable, so not offered.
        await SetChatbotAsync(enabled: true, provider: "nope");
        Assert.False((await ConfigAsync())["enabled"]!.GetValue<bool>());

        // Nothing about the provider — address, key or model — may reach a visitor's browser.
        await SetChatbotAsync(enabled: true);
        var json = (await ConfigAsync()).ToJsonString();
        Assert.DoesNotContain("ai.example.test", json);
        Assert.DoesNotContain("integration-test-key", json);
        Assert.DoesNotContain("test-model", json);
    }

    [Fact]
    public async Task A_visitor_must_agree_to_the_current_notice_before_the_first_question()
    {
        await SetChatbotAsync(enabled: true);
        var visitor = NewSession();
        await visitor.RefreshCsrfAsync();
        var before = await ScalarAsync<int>("SELECT COUNT(*) FROM chat.Sessions");

        var refused = await visitor.SendAsync(
            HttpMethod.Post, "/api/v1/chat/session", SessionBody(consent: false));
        var body = await ExpectProblemAsync(refused, HttpStatusCode.BadRequest, "ValidationFailed");
        Assert.True(body["errors"]!["consent"] is not null, body.ToJsonString());

        var outdated = await visitor.SendAsync(
            HttpMethod.Post, "/api/v1/chat/session", SessionBody(noticeVersion: "2020-01"));
        var outdatedBody = await ExpectProblemAsync(outdated, HttpStatusCode.BadRequest, "ValidationFailed");
        Assert.True(outdatedBody["errors"]!["noticeVersion"] is not null, outdatedBody.ToJsonString());

        // Neither refusal created a session.
        Assert.Equal(before, await ScalarAsync<int>("SELECT COUNT(*) FROM chat.Sessions"));
    }

    [Fact]
    public async Task An_answer_must_be_one_of_the_offered_choices()
    {
        await SetChatbotAsync(enabled: true);
        var visitor = NewSession();
        await visitor.RefreshCsrfAsync();

        var cases = new (object Body, string Field)[]
        {
            (SessionBody(language: "fr"), "language"),
            (SessionBody(skinType: "shiny"), "skinType"),
            (SessionBody(concern: "everything"), "concern"),
            (SessionBody(budget: new { amountEgp = 5 }), "budget.amountEgp"),
            (SessionBody(budget: new { amountEgp = ChatBudgetRanges.MaxAmountEgp + 1 }), "budget.amountEgp"),
            (SessionBody(budget: new { amountEgp = 200, range = "under_200" }), "budget"),
            (SessionBody(budget: new { range = "nope" }), "budget.range")
        };

        foreach (var (body, field) in cases)
        {
            var response = await visitor.SendAsync(HttpMethod.Post, "/api/v1/chat/session", body);
            var problem = await ExpectProblemAsync(response, HttpStatusCode.BadRequest, "ValidationFailed");
            Assert.True(
                problem["errors"]![field] is not null,
                $"{field} was expected to be refused, and this is what came back: {problem.ToJsonString()}");
        }
    }

    [Fact]
    public async Task A_started_session_is_a_cookie_whose_secret_exists_only_as_a_hash_on_the_server()
    {
        await SetChatbotAsync(enabled: true);
        var visitor = NewSession();
        await visitor.RefreshCsrfAsync();

        var (response, cookie, hash) = await StartAsync(visitor, SessionBody());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var setCookie = response.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith("luma_chat=", StringComparison.Ordinal));
        Assert.Contains("path=/api/v1/chat", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("expires=", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secure", setCookie, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(43, cookie.Length);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", cookie);
        Assert.Equal(1, await SessionsWithHashAsync(hash));

        // The database cannot be turned back into a cookie: the secret itself is nowhere.
        Assert.Equal(0, await ScalarAsync<int>(
            "SELECT COUNT(*) FROM chat.Sessions WHERE SecretHash = @secret", ("@secret", cookie)));
        Assert.Equal(64, hash.Length);
    }

    [Theory]
    [InlineData(10, "under_200")]
    [InlineData(199.99, "under_200")]
    [InlineData(200, "200_400")]
    [InlineData(399.99, "200_400")]
    [InlineData(400, "400_700")]
    [InlineData(999.99, "700_1000")]
    [InlineData(1000, "over_1000")]
    [InlineData(100000, "over_1000")]
    public async Task A_budget_amount_lands_in_the_band_it_belongs_to_and_is_kept_as_entered(double amount, string band)
    {
        await SetChatbotAsync(enabled: true);
        var visitor = NewSession();
        await visitor.RefreshCsrfAsync();

        var (response, _, hash) = await StartAsync(visitor, SessionBody(budget: new { amountEgp = amount }));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        Assert.Equal(band, await BandOfAsync(hash));
        Assert.Equal((decimal)amount, await BudgetOfAsync(hash));
    }

    [Fact]
    public async Task A_chosen_range_becomes_its_band_and_its_upper_limit()
    {
        await SetChatbotAsync(enabled: true);

        var middle = NewSession();
        await middle.RefreshCsrfAsync();
        var (response, _, hash) = await StartAsync(middle, SessionBody(budget: new { range = "200_400" }));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("200_400", await BandOfAsync(hash));
        Assert.Equal(400m, await BudgetOfAsync(hash));

        // Nothing is above the open-ended range, so it caps nothing.
        var open = NewSession();
        await open.RefreshCsrfAsync();
        var (openResponse, _, openHash) = await StartAsync(open, SessionBody(budget: new { range = "over_1000" }));
        Assert.Equal(HttpStatusCode.Created, openResponse.StatusCode);
        Assert.Equal("over_1000", await BandOfAsync(openHash));
        Assert.Null(await BudgetOfAsync(openHash));
    }

    [Fact]
    public async Task A_visitor_who_skips_the_questions_gets_a_working_session_and_can_answer_later()
    {
        await SetChatbotAsync(enabled: true);
        var visitor = NewSession();
        await visitor.RefreshCsrfAsync();

        var (started, cookie, hash) = await StartAsync(visitor, SessionBody(skinType: null, concern: null, budget: null));
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        var created = await ApiSession.ReadJsonAsync(started);
        Assert.True(created["active"]!.GetValue<bool>());
        Assert.Null(created["answers"]!["skinType"]);

        // The same visitor answers: the same session is updated, and no second cookie is issued.
        var updated = await visitor.SendAsync(
            HttpMethod.Post, "/api/v1/chat/session", SessionBody(skinType: "dry", concern: "dryness"));
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);

        Assert.Equal(cookie, ChatCookieValue(visitor));
        Assert.Equal(1, await ScalarAsync<int>(
            "SELECT COUNT(*) FROM chat.Sessions WHERE SecretHash = @hash", ("@hash", hash)));
        Assert.Equal("dry", await ScalarAsync<string>(
            "SELECT SkinType FROM chat.Sessions WHERE SecretHash = @hash", ("@hash", hash)));

        // Answering again with a question skipped clears the old answer rather than keeping it.
        await visitor.SendAsync(HttpMethod.Post, "/api/v1/chat/session", SessionBody(skinType: "dry", concern: null));
        Assert.Equal(1, await ScalarAsync<int>(
            "SELECT COUNT(*) FROM chat.Sessions WHERE SecretHash = @hash AND Concern IS NULL", ("@hash", hash)));
    }

    [Fact]
    public async Task A_cookie_the_server_never_issued_opens_a_new_session_rather_than_failing()
    {
        await SetChatbotAsync(enabled: true);

        foreach (var cookie in new[] { new string('a', 43), "not-a-cookie", new string('z', 500) })
        {
            var visitor = NewSession();
            await visitor.RefreshCsrfAsync();
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/chat/session")
            {
                Content = JsonContent(SessionBody())
            };
            request.Headers.Add("X-XSRF-TOKEN", visitor.Csrf);
            request.Headers.Add("Cookie", $"luma_chat={cookie}");

            var response = await visitor.Client.SendAsync(request);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            Assert.NotEqual(cookie, ChatCookieValue(visitor));
        }

        // And a session lookup with such a cookie answers "inactive" instead of erroring.
        var stale = NewSession();
        var lookup = new HttpRequestMessage(HttpMethod.Get, "/api/v1/chat/session");
        lookup.Headers.Add("Cookie", $"luma_chat={new string('a', 43)}");
        var answer = await stale.Client.SendAsync(lookup);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.False((await ApiSession.ReadJsonAsync(answer))["active"]!.GetValue<bool>());
    }

    [Fact]
    public async Task The_session_is_inactive_once_it_expires_or_the_notice_moves_on()
    {
        var visitor = await VisitorAsync();
        var hash = ChatSessionSecret.Hash(ChatCookieValue(visitor)!);

        var active = await ApiSession.ReadJsonAsync(await visitor.Client.GetAsync("/api/v1/chat/session"));
        Assert.True(active["active"]!.GetValue<bool>());
        Assert.Equal("oily", active["answers"]!["skinType"]!.GetValue<string>());

        await ExecuteSqlAsync(
            "UPDATE chat.Sessions SET ExpiresAtUtc = DATEADD(hour, -1, SYSUTCDATETIME()) WHERE SecretHash = @hash",
            ("@hash", hash));
        var expired = await ApiSession.ReadJsonAsync(await visitor.Client.GetAsync("/api/v1/chat/session"));
        Assert.False(expired["active"]!.GetValue<bool>());
        Assert.Null(expired["answers"]);

        visitor = await VisitorAsync();
        hash = ChatSessionSecret.Hash(ChatCookieValue(visitor)!);
        await ExecuteSqlAsync(
            "UPDATE chat.Sessions SET NoticeVersion = '2019-01' WHERE SecretHash = @hash", ("@hash", hash));
        var outdated = await ApiSession.ReadJsonAsync(await visitor.Client.GetAsync("/api/v1/chat/session"));
        Assert.False(outdated["active"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Deleting_the_session_erases_everything_recorded_under_it_and_expires_the_cookie()
    {
        var visitor = await VisitorAsync();
        var other = await VisitorAsync();
        var productId = await AddSkincareProductAsync("Deletion Cleanser Qd1", 120m);

        var hash = ChatSessionSecret.Hash(ChatCookieValue(visitor)!);
        var otherHash = ChatSessionSecret.Hash(ChatCookieValue(other)!);

        Ai.Sequence(
            FakeAiChatClient.Call("show_products", new { product_ids = new[] { productId } }),
            FakeAiChatClient.Say("Here it is."));
        await SendOkAsync(visitor, "A cleanser please");
        await visitor.SendAsync(
            HttpMethod.Post, "/api/v1/chat/events", new { type = "product_click", productId });

        Assert.Equal(1, await ScalarAsync<int>(
            "SELECT COUNT(*) FROM chat.Recommendations WHERE SessionId = (SELECT Id FROM chat.Sessions WHERE SecretHash = @hash)",
            ("@hash", hash)));
        Assert.Equal(1, await ScalarAsync<int>(
            "SELECT COUNT(*) FROM chat.Events WHERE SessionId = (SELECT Id FROM chat.Sessions WHERE SecretHash = @hash)",
            ("@hash", hash)));

        var deleted = await visitor.SendAsync(HttpMethod.Delete, "/api/v1/chat/session");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Contains(
            deleted.Headers.GetValues("Set-Cookie"),
            value => value.StartsWith("luma_chat=;", StringComparison.Ordinal) || value.Contains("luma_chat=;", StringComparison.Ordinal));

        Assert.Equal(0, await SessionsWithHashAsync(hash));
        Assert.Equal(0, await ScalarAsync<int>(
            "SELECT COUNT(*) FROM chat.Recommendations WHERE SessionId NOT IN (SELECT Id FROM chat.Sessions)"));
        Assert.Equal(0, await ScalarAsync<int>(
            "SELECT COUNT(*) FROM chat.Events WHERE SessionId NOT IN (SELECT Id FROM chat.Sessions)"));

        // Another visitor's session and its record are untouched.
        Assert.Equal(1, await SessionsWithHashAsync(otherHash));

        // Deleting again (or with no session at all) is still a quiet success.
        Assert.Equal(HttpStatusCode.NoContent, (await visitor.SendAsync(HttpMethod.Delete, "/api/v1/chat/session")).StatusCode);
    }

    [Fact]
    public async Task State_changing_chat_requests_need_the_forgery_token()
    {
        var visitor = await VisitorAsync();

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/chat/session")
        {
            Content = JsonContent(SessionBody(skinType: "dry"))
        };
        var response = await visitor.Client.SendAsync(request);
        await ExpectProblemAsync(response, HttpStatusCode.BadRequest, "CsrfVerificationFailed");
    }

    private static StringContent JsonContent(object body) =>
        new(System.Text.Json.JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json");
}
