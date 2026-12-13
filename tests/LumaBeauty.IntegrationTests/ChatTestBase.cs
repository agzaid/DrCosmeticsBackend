using System.Net;
using System.Text.Json.Nodes;
using LumaBeauty.Domain.Catalog;
using LumaBeauty.IntegrationTests.Infrastructure;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// The shopping assistant's tests share a database (one per class), a scripted AI provider (<see cref="Ai"/>) and the few moves
/// every test makes: switch the assistant on, become a visitor who agreed and answered, send a message, make some products.
/// xUnit builds a new instance of the class for every test, so <see cref="Conversation"/> is one conversation per test and the
/// provider's script and recorded requests start empty.
/// </summary>
public abstract class ChatTestBase : CatalogTestBase
{
    protected ChatTestBase(LumaBeautyApiFixture fixture) : base(fixture) => fixture.Ai.Reset();

    protected FakeAiChatClient Ai => Fixture.Ai;

    /// <summary>The conversation id messages are sent under unless a test says otherwise.</summary>
    protected Guid Conversation { get; } = Guid.NewGuid();

    /// <summary>
    /// Switches the assistant on or off straight in its settings table (the admin page does the same through a handler; its
    /// own tests cover that). The runtime does not remember the row in tests (Chatbot:SettingsCacheSeconds is 0).
    /// </summary>
    protected async Task SetChatbotAsync(bool enabled, string provider = "openai", string model = "test-model")
    {
        await ExecuteSqlAsync(
            """
            MERGE chat.Settings AS target
            USING (SELECT 1 AS Id) AS source ON target.Id = source.Id
            WHEN MATCHED THEN
                UPDATE SET Enabled = @enabled, Provider = @provider, Model = @model, UpdatedAtUtc = SYSUTCDATETIME()
            WHEN NOT MATCHED THEN
                INSERT (Id, Enabled, Provider, Model, UpdatedAtUtc) VALUES (1, @enabled, @provider, @model, SYSUTCDATETIME());
            """,
            ("@enabled", enabled),
            ("@provider", provider),
            ("@model", model));
    }

    /// <summary>The body of POST /api/v1/chat/session.</summary>
    protected static object SessionBody(
        string? skinType = null,
        string? concern = null,
        object? budget = null,
        string language = "en",
        bool consent = true,
        string noticeVersion = "2026-12") =>
        new { consent, noticeVersion, language, skinType, concern, budget };

    /// <summary>
    /// An anonymous visitor who has agreed to the notice and answered the questions, with the session cookie in their jar. The
    /// assistant is switched on first. The default answers are skin "oily", concern "acne" and no budget.
    /// </summary>
    protected async Task<ApiSession> VisitorAsync(
        string? skinType = "oily",
        string? concern = "acne",
        object? budget = null,
        string language = "en")
    {
        await SetChatbotAsync(enabled: true);
        var visitor = NewSession();
        await visitor.RefreshCsrfAsync();

        var response = await visitor.SendAsync(
            HttpMethod.Post, "/api/v1/chat/session", SessionBody(skinType, concern, budget, language));
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"start session -> {(int)response.StatusCode}: {text}");
        return visitor;
    }

    /// <summary>POST /api/v1/chat/messages.</summary>
    protected Task<HttpResponseMessage> SendAsync(
        ApiSession visitor,
        string message,
        Guid? conversationId = null,
        object[]? history = null,
        string language = "en") =>
        visitor.SendAsync(
            HttpMethod.Post,
            "/api/v1/chat/messages",
            new
            {
                message,
                conversationId = (conversationId ?? Conversation).ToString(),
                language,
                history = history ?? Array.Empty<object>()
            });

    /// <summary>Sends a message and expects 200; returns the reply body.</summary>
    protected async Task<JsonNode> SendOkAsync(
        ApiSession visitor,
        string message,
        Guid? conversationId = null,
        object[]? history = null,
        string language = "en")
    {
        var response = await SendAsync(visitor, message, conversationId, history, language);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"send message -> {(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    /// <summary>The problem+json body of a refused request, after checking the status.</summary>
    protected static async Task<JsonNode> ExpectProblemAsync(
        HttpResponseMessage response, HttpStatusCode status, string errorCode)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"expected {(int)status} {errorCode}, got {(int)response.StatusCode}: {text}");
        var body = JsonNode.Parse(text)!;
        Assert.Equal(errorCode, body["errorCode"]!.GetValue<string>());
        return body;
    }

    /// <summary>A new product id that cannot collide with another test's.</summary>
    protected static string NewProductId() => "chat-" + Guid.NewGuid().ToString("N")[..12];

    /// <summary>
    /// A skincare product with one variant (price, stock) that the assistant can find, in a department and brand of the
    /// seeded catalogue. <paramref name="nameEn"/> should be distinctive so a search finds exactly it.
    /// </summary>
    protected async Task<string> AddSkincareProductAsync(
        string nameEn,
        decimal price,
        int stock = 10,
        string? nameAr = null,
        string brandSlug = "luma-signature",
        string[]? skinTypes = null,
        ProductStatus status = ProductStatus.Published,
        string? descriptionEn = null)
    {
        var id = NewProductId();
        await AddProductsAsync(
        [
            new ProductSpec
            {
                Id = id,
                NameEn = nameEn,
                NameAr = nameAr ?? "منتج " + nameEn,
                DescriptionEn = descriptionEn ?? "A fixture product for the assistant's tests.",
                BrandSlug = brandSlug,
                CategorySlug = "skincare",
                SubCategory = "Cleanser",
                Price = price,
                SkinTypes = skinTypes ?? ["all"],
                Status = status,
                Variants = [new VariantSpec($"{id}-v1", $"SKU-{id}".ToUpperInvariant(), price, stock)]
            }
        ]);
        return id;
    }

    /// <summary>The raw value of the assistant's session cookie in a visitor's cookie jar, as the server issued it.</summary>
    protected static string? ChatCookieValue(ApiSession visitor)
    {
        lock (visitor.SetCookieValues)
        {
            var header = visitor.SetCookieValues.LastOrDefault(value => value.StartsWith("luma_chat=", StringComparison.Ordinal));
            return header?["luma_chat=".Length..].Split(';')[0];
        }
    }
}
