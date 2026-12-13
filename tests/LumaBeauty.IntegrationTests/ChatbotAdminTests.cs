using System.Net;
using System.Text.RegularExpressions;
using LumaBeauty.Application.Chatbot;
using LumaBeauty.IntegrationTests.Infrastructure;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// The assistant's two administration pages. What an administrator does on them is read back through the storefront's own
/// configuration endpoint and the database, so a page that only looked right would fail.
/// </summary>
public sealed partial class ChatbotAdminTests : ChatTestBase
{
    private const string SettingsPage = "/admin/chatbotsettings";
    private const string AnalyticsPage = "/admin/chatbotanalytics";
    private const string FixtureKey = "integration-test-key-not-a-secret";

    public ChatbotAdminTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    /// <summary>A browser signed in through the real sign-in form as a new administrator.</summary>
    private async Task<(AdminBrowser Browser, string UserId)> NewAdminBrowserAsync()
    {
        var (userId, email, password) = await CreateUserAsync($"admin-{Guid.NewGuid():N}@example.com", admin: true);
        var browser = AdminBrowser.For(Fixture);
        await browser.SignInAsync(email, password);
        return (browser, userId);
    }

    /// <summary>The settings form's fields, named as the page names them.</summary>
    private static Dictionary<string, string> Settings(bool enabled, string provider, string? model) => new()
    {
        ["Form.Enabled"] = enabled ? "true" : "false",
        ["Form.Provider"] = provider,
        ["Form.Model"] = model ?? string.Empty
    };

    private Task<HttpResponseMessage> SaveAsync(AdminBrowser browser, bool enabled, string provider, string? model) =>
        browser.PostFormAsync($"{SettingsPage}/save", Settings(enabled, provider, model), tokenPage: SettingsPage);

    private Task<bool> SavedEnabledAsync() =>
        ScalarAsync<bool>("SELECT Enabled FROM chat.Settings WHERE Id = 1");

    private Task<string?> SavedValueAsync(string column) =>
        ScalarAsync<string?>($"SELECT {column} FROM chat.Settings WHERE Id = 1");

    /// <summary>The storefront's view, which is what "switched on" has to mean.</summary>
    private async Task<bool> StorefrontEnabledAsync()
    {
        var response = await Fixture.CreateClient().GetAsync("/api/v1/chat/config");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ApiSession.ReadJsonAsync(response))["enabled"]!.GetValue<bool>();
    }

    [Fact]
    public async Task The_assistant_pages_are_closed_to_visitors_who_are_not_administrators()
    {
        var anonymous = AdminBrowser.For(Fixture);
        foreach (var path in new[] { SettingsPage, AnalyticsPage })
        {
            var challenge = await anonymous.GetAsync(path);
            Assert.Equal(HttpStatusCode.Redirect, challenge.StatusCode);
            Assert.Equal($"/admin/account/login?ReturnUrl={Uri.EscapeDataString(path)}", AdminBrowser.RedirectTarget(challenge));
        }

        var (customer, _) = await NewLoggedInSessionAsync();
        var denied = await customer.Client.GetAsync(SettingsPage);
        Assert.Equal(HttpStatusCode.Redirect, denied.StatusCode);
        Assert.StartsWith("/admin/account/denied", AdminBrowser.RedirectTarget(denied));
    }

    [Fact]
    public async Task The_page_lists_the_configured_providers_and_never_prints_a_key()
    {
        var (admin, _) = await NewAdminBrowserAsync();

        var settings = await admin.GetHtmlAsync(SettingsPage);

        // Both providers the deployment configures, each with the truth about its key, and the way to set one.
        Assert.Contains("data-provider=\"openai\"", settings);
        Assert.Contains("data-provider=\"keyless\"", settings);
        Assert.Contains("data-key-configured=\"true\"", settings);
        Assert.Contains("data-key-configured=\"false\"", settings);
        Assert.Contains("Chatbot:Providers:", settings);

        // A key is never printed, and the page has no field that could carry one back to the server.
        Assert.DoesNotContain(FixtureKey, settings);
        Assert.DoesNotContain("name=\"Form.ApiKey\"", settings);
        Assert.DoesNotContain("name=\"Form.BaseUrl\"", settings);

        var analytics = await admin.GetHtmlAsync(AnalyticsPage);
        Assert.Contains("Chatbot analytics", analytics);
        Assert.DoesNotContain(FixtureKey, analytics);
    }

    [Fact]
    public async Task Saving_the_choice_switches_the_assistant_on_and_off_for_the_storefront()
    {
        var (admin, userId) = await NewAdminBrowserAsync();

        var saved = await SaveAsync(admin, enabled: true, "openai", "test-model");
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal(SettingsPage, AdminBrowser.RedirectTarget(saved));

        var afterSave = await admin.GetHtmlAsync(SettingsPage);
        Assert.Contains("flash-success", afterSave);
        Assert.True(await SavedEnabledAsync());
        Assert.Equal("openai", await SavedValueAsync("Provider"));
        Assert.Equal("test-model", await SavedValueAsync("Model"));
        Assert.Equal(userId, await SavedValueAsync("UpdatedBy"));
        Assert.True(await StorefrontEnabledAsync());

        var switchedOff = await SaveAsync(admin, enabled: false, "openai", "test-model");
        Assert.Equal(HttpStatusCode.Redirect, switchedOff.StatusCode);
        Assert.False(await SavedEnabledAsync());
        Assert.False(await StorefrontEnabledAsync());
    }

    [Fact]
    public async Task The_assistant_cannot_be_switched_on_without_a_usable_provider()
    {
        var (admin, _) = await NewAdminBrowserAsync();

        // A provider key the server does not know.
        var unknown = await SaveAsync(admin, enabled: true, "nope", string.Empty);
        var unknownPage = await unknown.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, unknown.StatusCode);
        Assert.Contains("Choose one of the providers configured on the server.", unknownPage);
        Assert.False(await SavedEnabledAsync());

        // A provider the deployment configured without a key: listed, choosable, but not usable.
        var keyless = await SaveAsync(admin, enabled: true, "keyless", string.Empty);
        var keylessPage = await keyless.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, keyless.StatusCode);
        Assert.Contains("No API key is configured for &quot;keyless&quot;", keylessPage);
        Assert.False(await SavedEnabledAsync());

        // A model name that is not a model name.
        var badModel = await SaveAsync(admin, enabled: true, "openai", "test model!");
        var badModelPage = await badModel.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, badModel.StatusCode);
        Assert.Contains("The model may use letters, digits and", badModelPage);
        Assert.False(await SavedEnabledAsync());
    }

    [Fact]
    public async Task A_test_message_says_whether_the_provider_answered_and_why_it_did_not()
    {
        var (admin, _) = await NewAdminBrowserAsync();

        Ai.Sequence(FakeAiChatClient.Say("OK"));
        var passed = await admin.PostFormAsync($"{SettingsPage}/test", new Dictionary<string, string>(), tokenPage: SettingsPage);
        Assert.Equal(HttpStatusCode.Redirect, passed.StatusCode);

        var passedPage = await admin.GetHtmlAsync(SettingsPage);
        Assert.Contains("flash-success", passedPage);
        Assert.Contains("Test passed.", passedPage);
        Assert.Contains("data-usage=\"requests\"", passedPage);

        Ai.FailWith(AiFailure.Authentication, 401);
        var failed = await admin.PostFormAsync($"{SettingsPage}/test", new Dictionary<string, string>(), tokenPage: SettingsPage);
        Assert.Equal(HttpStatusCode.Redirect, failed.StatusCode);

        var failedPage = await admin.GetHtmlAsync(SettingsPage);
        Assert.Contains("flash-danger", failedPage);
        Assert.Contains("The provider refused the API key (HTTP 401).", failedPage);
        Assert.DoesNotContain(FixtureKey, failedPage);
    }

    [Fact]
    public async Task The_analytics_page_counts_sessions_answers_and_product_actions_in_the_chosen_window()
    {
        var (admin, _) = await NewAdminBrowserAsync();
        var productId = await AddSkincareProductAsync("Analytics Serum Qz9", 410m, nameAr: "سيروم التحليلات");

        var before = await admin.GetHtmlAsync($"{AnalyticsPage}?days=7");
        var dryBefore = CountOf(before, "skin-dry");
        var sessionsBefore = Metric(before, "sessions");

        var recent = Guid.NewGuid();
        var recentQuiet = Guid.NewGuid();
        var fortyDaysAgo = Guid.NewGuid();
        var old = Guid.NewGuid();
        await InsertSessionAsync(recent, "dry", "dark_spots", messages: 3);
        await InsertSessionAsync(recentQuiet, "dry", null, messages: 0);
        await InsertSessionAsync(fortyDaysAgo, "dry", null, messages: 1, createdDaysAgo: 40);
        await InsertSessionAsync(old, "dry", null, messages: 5, createdDaysAgo: 200);

        // Two products shown to one visitor, one opened, one added to the bag.
        await ExecuteSqlAsync(
            """
            INSERT INTO chat.Recommendations (SessionId, ProductId, CreatedAtUtc)
            VALUES (@a, @product, SYSUTCDATETIME()), (@b, @product, SYSUTCDATETIME());
            INSERT INTO chat.Events (SessionId, EventType, ProductId, CreatedAtUtc)
            VALUES (@a, 'product_click', @product, SYSUTCDATETIME()), (@a, 'add_to_cart', @product, SYSUTCDATETIME());
            """,
            ("@a", recent),
            ("@b", recentQuiet),
            ("@product", productId));

        var week = await admin.GetHtmlAsync($"{AnalyticsPage}?days=7");
        Assert.Equal(dryBefore + 2, CountOf(week, "skin-dry"));
        Assert.Equal(sessionsBefore + 2, Metric(week, "sessions"));
        Assert.Equal(1, CountOf(week, "concern-dark_spots") - CountOf(before, "concern-dark_spots"));

        var quarter = await admin.GetHtmlAsync($"{AnalyticsPage}?days=90");
        Assert.Equal(dryBefore + 3, CountOf(quarter, "skin-dry"));

        // The recommended product, its counts, and no way to trace a visitor from it.
        Assert.Contains($"data-product=\"{productId}\"", week);
        var row = RowOf(week, productId);
        Assert.Equal(new[] { 2, 1, 1 }, NumbersInRow(row).Take(3).ToArray());
        Assert.DoesNotContain(recent.ToString(), week);
        Assert.DoesNotContain(recentQuiet.ToString(), week);

        // 200 days ago is outside every window the page offers.
        Assert.DoesNotContain(old.ToString(), week);
    }

    [Fact]
    public async Task Every_change_is_a_post_that_needs_the_forgery_token()
    {
        var (admin, _) = await NewAdminBrowserAsync();

        var noToken = await admin.Client.PostAsync(
            $"{SettingsPage}/save",
            new FormUrlEncodedContent(Settings(enabled: true, "openai", string.Empty)));
        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
        Assert.Null(await SavedValueAsync("Enabled"));

        foreach (var path in new[] { $"{SettingsPage}/save", $"{SettingsPage}/test" })
        {
            // A GET to a POST-only address is refused; the method is in the action's own declaration either way.
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(path)).StatusCode);
        }
    }

    // ---- Arranging rows the pages read ------------------------------------------------------------------------------

    /// <summary>A visitor's row, with the canonical codes an answered (or skipped) question leaves.</summary>
    private Task ExecuteSessionInsertAsync(
        Guid id, string skin, string? concern, int messages, int createdDaysAgo, string hash) =>
        ExecuteSqlAsync(
            """
            INSERT INTO chat.Sessions
                (Id, SecretHash, CreatedAtUtc, ExpiresAtUtc, ConsentedAtUtc, NoticeVersion, Language,
                 SkinType, Concern, BudgetBand, MessageCount, TokensUsed, ConversationMessageCount, DayMessageCount, DayTokenCount)
            VALUES
                (@id, @hash, DATEADD(day, -@days, SYSUTCDATETIME()), DATEADD(day, 30, SYSUTCDATETIME()), SYSUTCDATETIME(),
                 '2026-12', 'ar', @skin, @concern, NULL, @messages, 120, @messages, @messages, 120);
            """,
            ("@id", id),
            ("@hash", hash),
            ("@skin", skin),
            ("@concern", (object?)concern ?? DBNull.Value),
            ("@messages", messages),
            ("@days", createdDaysAgo));

    private async Task InsertSessionAsync(Guid id, string skin, string? concern, int messages, int createdDaysAgo = 0) =>
        await ExecuteSessionInsertAsync(id, skin, concern, messages, createdDaysAgo, NewHash());

    private static string NewHash() => Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");

    // ---- Reading the rendered page ----------------------------------------------------------------------------------

    /// <summary>The count shown beside a distribution row, such as <c>skin-dry</c>.</summary>
    private static int CountOf(string html, string row)
    {
        var match = Regex.Match(html, $@"data-row=""{Regex.Escape(row)}"" data-count=""(\d+)""");
        Assert.True(match.Success, $"The page has no row data-row=\"{row}\".");
        return int.Parse(match.Groups[1].Value);
    }

    /// <summary>The number in a metric card, such as <c>sessions</c>.</summary>
    private static int Metric(string html, string metric)
    {
        var match = Regex.Match(
            html, $@"data-metric=""{Regex.Escape(metric)}"">.*?<div class=""metric-value"">(\d+)</div>", RegexOptions.Singleline);
        Assert.True(match.Success, $"The page has no metric data-metric=\"{metric}\".");
        return int.Parse(match.Groups[1].Value);
    }

    /// <summary>The table row that names a product.</summary>
    private static string RowOf(string html, string productId)
    {
        var match = Regex.Match(html, $@"<tr data-product=""{Regex.Escape(productId)}"">(.*?)</tr>", RegexOptions.Singleline);
        Assert.True(match.Success, $"The page has no row for product {productId}.");
        return match.Groups[1].Value;
    }

    /// <summary>The numbers in a row's cells, left to right (the product id, which is a word, is skipped).</summary>
    [GeneratedRegex(@"<td class=""text-end"">(\d+)</td>")]
    private static partial Regex NumberCell();

    private static IEnumerable<int> NumbersInRow(string row) =>
        NumberCell().Matches(row).Select(match => int.Parse(match.Groups[1].Value));
}
