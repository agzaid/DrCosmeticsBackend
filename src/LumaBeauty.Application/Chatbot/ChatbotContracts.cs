using System.Text.Json.Serialization;

namespace LumaBeauty.Application.Chatbot;

/// <summary>
/// The version of the privacy notice the storefront shows before the first chat. It is stored with each visitor's consent,
/// and a session whose version is not this one is asked again. Change it whenever the notice changes in substance (what is
/// kept, for how long, or who processes it).
/// </summary>
public static class ChatbotNotice
{
    public const string CurrentVersion = "2026-12";
}

public sealed record ChatBudgetRangeDto(string Code, decimal MinEgp, decimal? MaxEgp);

/// <summary>What the storefront needs to know before it shows the assistant at all. Contains nothing about the provider.</summary>
public sealed record ChatConfigDto(
    bool Enabled,
    string NoticeVersion,
    int MaxMessageLength,
    int MaxConversationMessages,
    int RetentionDays,
    int SessionDays,
    decimal MinBudgetEgp,
    decimal MaxBudgetEgp,
    IReadOnlyList<ChatBudgetRangeDto> BudgetRanges);

/// <summary>The three answers as canonical codes; a skipped question is null.</summary>
public sealed record ChatAnswersDto(string? SkinType, string? Concern, string? BudgetBand, decimal? BudgetMaxEgp);

/// <summary>
/// The visitor's session as the storefront may see it. An inactive session carries nothing else (the optional members are
/// left out of the JSON), so "no session" and "someone else's session" cannot be told apart.
/// </summary>
public sealed record ChatSessionDto(
    bool Active,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ChatAnswersDto? Answers = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Language = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTime? ExpiresAtUtc = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? NoticeVersion = null)
{
    public static ChatSessionDto Inactive { get; } = new(false);
}

/// <summary>Either an amount in EGP or one of the predefined ranges; never both.</summary>
public sealed record ChatBudgetInput(decimal? AmountEgp, string? Range);

public sealed record StartChatSessionRequest(
    bool Consent,
    string? NoticeVersion,
    string? Language,
    string? SkinType,
    string? Concern,
    ChatBudgetInput? Budget);

/// <param name="Created">True when a new session was made (the caller then sets the cookie from <paramref name="NewSecret"/>).</param>
/// <param name="NewSecret">The cookie's value; only ever returned once, when the session is created.</param>
public sealed record StartChatSessionResult(
    ChatSessionDto Session, bool Created, string? NewSecret, DateTime? CookieExpiresAtUtc);

public sealed record ChatHistoryMessage(string? Role, string? Content, IReadOnlyList<string>? ProductIds);

public sealed record ChatMessageRequest(
    string? Message,
    string? ConversationId,
    string? Language,
    IReadOnlyList<ChatHistoryMessage>? History);

/// <param name="Reply">Plain text. The storefront shows it as text, never as markup.</param>
/// <param name="ProductIds">Catalogue ids the server has just verified are published and in stock, in display order.</param>
public sealed record ChatReplyDto(string Reply, IReadOnlyList<string> ProductIds, int ConversationMessagesRemaining);

public sealed record ChatEventRequest(string? Type, string? ProductId);

// ---- What an administrator sees ---------------------------------------------------------------------------------

/// <summary>One configured AI provider. Never carries the key: only whether one is set.</summary>
public sealed record ChatbotProviderDto(
    string Key,
    string DisplayName,
    string Kind,
    string Host,
    bool ApiKeyConfigured,
    bool AddressValid,
    string DefaultModel,
    IReadOnlyList<string> KnownModels);

public sealed record ChatbotSettingsDto(
    bool Enabled,
    string Provider,
    string Model,
    string EffectiveProvider,
    string EffectiveModel,
    ChatbotProblem Problem,
    DateTime? UpdatedAtUtc,
    string? UpdatedBy);

public sealed record ChatbotSettingsWriteDto(bool Enabled, string? Provider, string? Model);

/// <summary>The limits in force, shown read-only: they are deployment configuration.</summary>
public sealed record ChatbotLimitsDto(
    int MaxMessageLength,
    int MaxConversationMessages,
    int MaxMessagesPerDay,
    int MinSecondsBetweenMessages,
    long MaxTokensPerSessionPerDay,
    long DailyTokenLimit,
    decimal DailySpendLimitUsd,
    int MaxOutputTokens,
    int SessionDays,
    int RetentionDays);

public sealed record ChatbotUsageDto(
    int Requests, int FailedRequests, long InputTokens, long OutputTokens, decimal EstimatedCostUsd);

public sealed record ChatbotSettingsPageDto(
    ChatbotSettingsDto Settings,
    IReadOnlyList<ChatbotProviderDto> Providers,
    ChatbotLimitsDto Limits,
    ChatbotUsageDto UsageToday);

public sealed record ChatbotConnectionTestDto(bool Success, int LatencyMs, string Message);

/// <param name="Code">The canonical answer code, or <c>not_answered</c> for visitors who skipped the question.</param>
public sealed record ChatCountDto(string Code, int Count);

public sealed record ChatProductStatDto(
    string ProductId, string? NameEn, string? NameAr, int Recommended, int Clicks, int AddedToCart);

/// <summary>Aggregates only: no row here, or behind it, identifies a visitor.</summary>
public sealed record ChatbotAnalyticsDto(
    DateTime FromUtc,
    DateTime ToUtc,
    int Sessions,
    int SessionsWithMessages,
    int Messages,
    int Recommendations,
    int DistinctProductsRecommended,
    int ProductClicks,
    int AddToCartEvents,
    IReadOnlyList<ChatCountDto> SkinTypes,
    IReadOnlyList<ChatCountDto> Concerns,
    IReadOnlyList<ChatCountDto> BudgetBands,
    IReadOnlyList<ChatProductStatDto> TopProducts,
    ChatbotUsageDto Usage);
