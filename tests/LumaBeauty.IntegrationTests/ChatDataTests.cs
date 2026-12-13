using System.Net;
using System.Text.Json.Nodes;
using LumaBeauty.Application.Chatbot;
using LumaBeauty.Infrastructure.Maintenance;
using LumaBeauty.IntegrationTests.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// What the assistant keeps, for how long, and what it must never keep. These are the promises the privacy notice makes to a
/// customer and the migration makes to the business, so each is checked against the database itself.
/// </summary>
public sealed class ChatDataTests : ChatTestBase
{
    public ChatDataTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task Neither_the_customers_words_nor_the_models_answer_are_stored_or_logged()
    {
        var visitor = await VisitorAsync();
        const string customerSaid = "كرريم مرطب للبشرة الجافة من فضلك zq-customer-8f2";
        const string modelSaid = "جربّي هذا المرطب ثم اسأليني zq-model-8f2";
        const string historySaid = "earlier turn zq-history-8f2";

        Ai.Sequence(FakeAiChatClient.Say(modelSaid));
        await SendOkAsync(
            visitor,
            customerSaid,
            history: [new { role = "user", content = historySaid }]);

        // Every character column of every table the assistant owns.
        var columns = await QueryAsync(
            """
            SELECT TABLE_NAME, COLUMN_NAME
            FROM INFORMATION_SCHEMA.COLUMNS
            WHERE TABLE_SCHEMA = 'chat'
              AND DATA_TYPE IN ('nvarchar', 'varchar', 'nchar', 'char', 'xml')
            """);

        Assert.NotEmpty(columns);
        foreach (var (table, column) in columns)
        {
            var found = await ScalarAsync<int>(
                $"SELECT COUNT(*) FROM [chat].[{table}] WHERE [{column}] LIKE N'%zq-%'");
            Assert.True(found == 0, $"chat.{table}.{column} holds chat text ({found} row(s)).");
        }

        // Nor in the log: the message, the answer, the cookie's secret and the provider's key stay out of it.
        var log = Fixture.Logs.Text;
        Assert.DoesNotContain("zq-customer-8f2", log);
        Assert.DoesNotContain("zq-model-8f2", log);
        Assert.DoesNotContain("zq-history-8f2", log);
        Assert.DoesNotContain(ChatCookieValue(visitor)!, log);
        Assert.DoesNotContain("integration-test-key-not-a-secret", log);
    }

    [Fact]
    public async Task A_tap_or_a_bag_is_recorded_only_for_a_product_the_assistant_showed_this_visitor()
    {
        var shown = await AddSkincareProductAsync("Event Cream Qf1", 210m);
        var neverShown = await AddSkincareProductAsync("Event Cream Qf2", 210m);

        var visitor = await VisitorAsync();
        var other = await VisitorAsync();
        Ai.Sequence(
            FakeAiChatClient.Call("show_products", new { product_ids = new[] { shown } }),
            FakeAiChatClient.Say("Here it is."));
        await SendOkAsync(visitor, "A cream");

        var hash = ChatSessionSecret.Hash(ChatCookieValue(visitor)!);
        Task<int> RowsAsync(string productId) => ScalarAsync<int>(
            """
            SELECT COUNT(*) FROM chat.Events e
            JOIN chat.Sessions s ON s.Id = e.SessionId
            WHERE s.SecretHash = @hash AND e.ProductId = @product
            """,
            ("@hash", hash),
            ("@product", productId));

        Assert.Equal(HttpStatusCode.NoContent, (await RecordAsync(visitor, "product_click", shown)).StatusCode);
        Assert.Equal(1, await RowsAsync(shown));

        // Something never recommended to this visitor, even though it exists: nothing recorded, no error shown to a page.
        Assert.Equal(HttpStatusCode.NoContent, (await RecordAsync(visitor, "add_to_cart", neverShown)).StatusCode);
        Assert.Equal(0, await RowsAsync(neverShown));

        // Another visitor's recommendation is not this visitor's to report.
        Assert.Equal(HttpStatusCode.NoContent, (await RecordAsync(other, "product_click", shown)).StatusCode);
        Assert.Equal(1, await RowsAsync(shown));

        await ExpectProblemAsync(
            await RecordAsync(visitor, "purchase", shown), HttpStatusCode.BadRequest, "ValidationFailed");
        await ExpectProblemAsync(
            await RecordAsync(visitor, "product_click", "has spaces!"), HttpStatusCode.BadRequest, "ValidationFailed");

        var anonymous = NewSession();
        await anonymous.RefreshCsrfAsync();
        await ExpectProblemAsync(
            await anonymous.SendAsync(
                HttpMethod.Post, "/api/v1/chat/events", new { type = "product_click", productId = shown }),
            HttpStatusCode.Unauthorized,
            "ChatSessionRequired");
    }

    [Fact]
    public async Task A_session_that_is_never_seen_again_is_erased_with_everything_recorded_under_it()
    {
        var product = await AddSkincareProductAsync("Retention Cream Qg1", 260m);
        var old = await VisitorAsync();
        var fresh = await VisitorAsync();

        Ai.Sequence(
            FakeAiChatClient.Call("show_products", new { product_ids = new[] { product } }),
            FakeAiChatClient.Say("Here."));
        await SendOkAsync(old, "A cream");
        await RecordAsync(old, "add_to_cart", product);

        var oldHash = ChatSessionSecret.Hash(ChatCookieValue(old)!);
        var freshHash = ChatSessionSecret.Hash(ChatCookieValue(fresh)!);
        await ExecuteSqlAsync(
            "UPDATE chat.Sessions SET CreatedAtUtc = DATEADD(day, -100, SYSUTCDATETIME()) WHERE SecretHash = @hash",
            ("@hash", oldHash));

        await using var scope = Fixture.Services.CreateAsyncScope();
        var purger = new RetentionPurger(
            scope.ServiceProvider.GetRequiredService<LumaBeauty.Infrastructure.Persistence.ApplicationDbContext>(),
            new RetentionOptions(BatchSize: 2));
        var result = await purger.PurgeAsync(DateTime.UtcNow);

        Assert.Equal(1, result.ChatSessions);
        Assert.Equal(0, await ScalarAsync<int>(
            "SELECT COUNT(*) FROM chat.Sessions WHERE SecretHash = @hash", ("@hash", oldHash)));
        Assert.Equal(1, await ScalarAsync<int>(
            "SELECT COUNT(*) FROM chat.Sessions WHERE SecretHash = @hash", ("@hash", freshHash)));

        // The children went with it, and the usage totals (which carry no personal data) are still there.
        Assert.Equal(0, await ScalarAsync<int>("SELECT COUNT(*) FROM chat.Recommendations WHERE SessionId NOT IN (SELECT Id FROM chat.Sessions)"));
        Assert.Equal(0, await ScalarAsync<int>("SELECT COUNT(*) FROM chat.Events WHERE SessionId NOT IN (SELECT Id FROM chat.Sessions)"));
        Assert.True(await ScalarAsync<int>("SELECT COUNT(*) FROM chat.UsageDaily") >= 1);
    }

    [Theory]
    [InlineData("SkinType = 'shiny'")]
    [InlineData("Concern = 'everything'")]
    [InlineData("Language = 'fr'")]
    [InlineData("BudgetBand = 'huge'")]
    [InlineData("BudgetMaxEgp = 0")]
    [InlineData("MessageCount = -1")]
    public async Task The_table_refuses_an_answer_that_is_not_one_of_the_canonical_values(string assignment)
    {
        var hash = ChatSessionSecret.Hash(ChatSessionSecret.Generate());
        var error = await Assert.ThrowsAsync<SqlException>(() => ExecuteSqlAsync(
            $"""
            INSERT INTO chat.Sessions
                (Id, SecretHash, CreatedAtUtc, ExpiresAtUtc, ConsentedAtUtc, NoticeVersion, Language, MessageCount,
                 TokensUsed, ConversationMessageCount, DayMessageCount, DayTokenCount)
            VALUES (NEWID(), @hash, SYSUTCDATETIME(), DATEADD(day, 30, SYSUTCDATETIME()), SYSUTCDATETIME(),
                    '2026-12', 'en', 0, 0, 0, 0, 0);
            UPDATE chat.Sessions SET {assignment} WHERE SecretHash = @hash;
            """,
            ("@hash", hash)));

        Assert.Contains("CHECK", error.Message, StringComparison.OrdinalIgnoreCase);

        // The row that was being written kept the values it was inserted with: the refused one never landed.
        Assert.Equal(1, await ScalarAsync<int>(
            """
            SELECT COUNT(*) FROM chat.Sessions
            WHERE SecretHash = @hash AND SkinType IS NULL AND Concern IS NULL AND Language = 'en'
              AND BudgetBand IS NULL AND BudgetMaxEgp IS NULL AND MessageCount = 0
            """,
            ("@hash", hash)));
    }

    [Fact]
    public async Task The_usage_totals_add_up_even_when_many_turns_finish_at_once()
    {
        var day = DateTime.UtcNow.Date.AddDays(-200); // a quiet day no other test touches
        const int writers = 20;

        var tasks = Enumerable.Range(0, writers).Select(async _ =>
        {
            await using var scope = Fixture.Services.CreateAsyncScope();
            var usage = scope.ServiceProvider.GetRequiredService<IChatUsageStore>();
            await usage.AddAsync(day, new AiUsage(10, 5), 0.0001m, failed: false, CancellationToken.None);
        });
        await Task.WhenAll(tasks);

        Assert.Equal(1, await ScalarAsync<int>(
            "SELECT COUNT(*) FROM chat.UsageDaily WHERE Date = @day", ("@day", day)));
        Assert.Equal(writers, await ScalarAsync<int>(
            "SELECT Requests FROM chat.UsageDaily WHERE Date = @day", ("@day", day)));
        Assert.Equal(writers * 10L, await ScalarAsync<long>(
            "SELECT InputTokens FROM chat.UsageDaily WHERE Date = @day", ("@day", day)));
        Assert.Equal(writers * 0.0001m, await ScalarAsync<decimal>(
            "SELECT EstimatedCostUsd FROM chat.UsageDaily WHERE Date = @day", ("@day", day)));
    }

    private Task<HttpResponseMessage> RecordAsync(ApiSession visitor, string type, string productId) =>
        visitor.SendAsync(HttpMethod.Post, "/api/v1/chat/events", new { type, productId });

    private async Task<IReadOnlyList<(string Table, string Column)>> QueryAsync(string sql)
    {
        await using var connection = new SqlConnection(Fixture.ApplicationConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();

        var rows = new List<(string, string)>();
        while (await reader.ReadAsync())
        {
            rows.Add((reader.GetString(0), reader.GetString(1)));
        }

        return rows;
    }
}
