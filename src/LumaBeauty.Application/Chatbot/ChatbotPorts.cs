using LumaBeauty.Domain.Chat;

namespace LumaBeauty.Application.Chatbot;

/// <summary>
/// Everything that bounds the assistant's cost and abuse, from deployment configuration (<c>Chatbot:Limits</c>). The
/// defaults are what runs when nothing is configured; a value of zero turns a global ceiling off.
/// </summary>
public sealed record ChatLimits
{
    /// <summary>The longest message a customer may send, in characters.</summary>
    public int MaxMessageLength { get; init; } = 500;

    /// <summary>How many earlier messages of the conversation the model sees.</summary>
    public int MaxHistoryMessages { get; init; } = 12;

    public int MaxHistoryMessageLength { get; init; } = 1000;

    /// <summary>The most customer messages in one conversation (the browser starts a new one on request).</summary>
    public int MaxConversationMessages { get; init; } = 30;

    /// <summary>The most messages one visitor may send in 24 hours.</summary>
    public int MaxMessagesPerDay { get; init; } = 60;

    /// <summary>The shortest pause between two messages of one visitor.</summary>
    public int MinSecondsBetweenMessages { get; init; } = 2;

    /// <summary>The most model tokens one visitor may use in 24 hours.</summary>
    public long MaxTokensPerSessionPerDay { get; init; } = 60_000;

    /// <summary>The most model tokens all visitors together may use in a day.</summary>
    public long DailyTokenLimit { get; init; } = 2_000_000;

    /// <summary>The most all visitors together may cost in a day, in US dollars; needs the model's price to be configured.</summary>
    public decimal DailySpendLimitUsd { get; init; } = 5m;

    /// <summary>The most the model may write in one answer.</summary>
    public int MaxOutputTokens { get; init; } = 700;

    /// <summary>How many times the model may call tools in one turn before it has to answer.</summary>
    public int MaxToolRounds { get; init; } = 4;

    public int MaxToolCallsPerRound { get; init; } = 4;

    /// <summary>The time one customer message may take, tools and provider calls together.</summary>
    public int TurnTimeoutSeconds { get; init; } = 45;

    /// <summary>How long a visitor's cookie, and with it the session, lasts.</summary>
    public int SessionDays { get; init; } = 30;

    /// <summary>How long the rows of a session are kept (the retention purge deletes them after this).</summary>
    public int RetentionDays { get; init; } = 90;
}

/// <summary>What a million tokens cost, in and out, for the model in use.</summary>
public sealed record ChatPricing(decimal InputUsdPerMillionTokens, decimal OutputUsdPerMillionTokens)
{
    public decimal CostUsd(AiUsage usage) =>
        usage.InputTokens / 1_000_000m * InputUsdPerMillionTokens
        + usage.OutputTokens / 1_000_000m * OutputUsdPerMillionTokens;
}

/// <summary>Why the selected provider and model cannot be used yet. <see cref="None"/> means they can.</summary>
public enum ChatbotProblem
{
    None,
    UnknownProvider,
    ApiKeyMissing,
    AddressInvalid,
    ModelMissing,

    /// <summary>A spending limit is set, but the model has no configured price, so the limit could not be enforced.</summary>
    PricesMissing
}

/// <summary>One provider and model, judged for use.</summary>
public sealed record ChatbotSelection(string ProviderKey, string Model, ChatbotProblem Problem, ChatPricing? Pricing)
{
    public bool Ready => Problem == ChatbotProblem.None;
}

/// <param name="Enabled">An administrator switched it on.</param>
/// <param name="Available">Enabled, and the provider and model are usable: the only state in which a customer can chat.</param>
public sealed record ChatbotRuntimeState(bool Enabled, bool Available, ChatbotSelection Selection);

/// <summary>
/// What is in force right now: the administrator's switch and choice (from the database, held briefly in memory) judged
/// against the deployment's configuration (providers, keys, limits, prices).
/// </summary>
public interface IChatbotRuntime
{
    ChatLimits Limits { get; }

    Task<ChatbotRuntimeState> GetStateAsync(CancellationToken cancellationToken = default);

    /// <summary>Every configured provider, for the administrator's choice. Never exposes a key.</summary>
    IReadOnlyList<ChatbotProviderDto> DescribeProviders();

    /// <summary>Judges a provider and model (empty means the configured default) without touching the database.</summary>
    ChatbotSelection Evaluate(string? providerKey, string? model);

    /// <summary>Forgets what was read from the database, so a change an administrator just saved applies at once.</summary>
    void Invalidate();
}

public interface IChatSessionRepository
{
    /// <summary>
    /// The session the secret opens: unexpired, tracked for update. Null for no secret, an unknown one and an expired one
    /// alike, so a caller cannot tell them apart.
    /// </summary>
    Task<ChatSession?> FindAsync(string? secret, DateTime nowUtc, CancellationToken cancellationToken = default);

    Task AddAsync(ChatSession session, CancellationToken cancellationToken = default);

    /// <summary>Stages one row per product; saved with the unit of work.</summary>
    Task AddRecommendationsAsync(
        Guid sessionId,
        IReadOnlyCollection<string> productIds,
        DateTime nowUtc,
        CancellationToken cancellationToken = default);

    Task AddEventAsync(
        Guid sessionId,
        ChatEventType type,
        string productId,
        DateTime nowUtc,
        CancellationToken cancellationToken = default);

    /// <summary>Was the product shown to this session? Clicks and bag additions are only counted for products that were.</summary>
    Task<bool> WasRecommendedAsync(Guid sessionId, string productId, CancellationToken cancellationToken = default);

    Task<int> CountEventsAsync(Guid sessionId, CancellationToken cancellationToken = default);

    /// <summary>Adds to the session's token counters in one atomic statement, which saves itself.</summary>
    Task AddUsageAsync(Guid sessionId, long tokens, CancellationToken cancellationToken = default);

    /// <summary>Deletes the session the secret opens with everything recorded under it, in one statement. False when there is none.</summary>
    Task<bool> DeleteAsync(string? secret, CancellationToken cancellationToken = default);
}

/// <summary>The day's usage across all visitors: what the daily token and spending limits are checked against.</summary>
public interface IChatUsageStore
{
    /// <summary>The usage of the UTC day containing <paramref name="nowUtc"/>; zeros when nothing was used yet.</summary>
    Task<ChatUsageDay> GetDayAsync(DateTime nowUtc, CancellationToken cancellationToken = default);

    /// <summary>Adds to the day's totals in one atomic statement (creating the day's row if needed), which saves itself.</summary>
    Task AddAsync(
        DateTime nowUtc,
        AiUsage usage,
        decimal estimatedCostUsd,
        bool failed,
        CancellationToken cancellationToken = default);
}

public interface IChatbotSettingsRepository
{
    /// <summary>The settings row, tracked; null until an administrator first saves.</summary>
    Task<ChatbotSettings?> GetAsync(CancellationToken cancellationToken = default);

    Task AddAsync(ChatbotSettings settings, CancellationToken cancellationToken = default);
}

public interface IChatAnalyticsReadQueries
{
    Task<ChatbotAnalyticsDto> GetAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default);
}

// ---- The catalogue, as the assistant's tools see it ------------------------------------------------------------

/// <summary>
/// What the database is asked for. The hard filters below are all applied in SQL; relevance is the toolbox's business.
/// Whatever is asked, only published products with a purchasable variant (active, with stock) are ever returned.
/// </summary>
/// <param name="Keywords">Matched, any of them, against names, brand, type, descriptions and ingredients. Empty means no text filter.</param>
/// <param name="Category">A department slug.</param>
/// <param name="SkinType">A product skin-type tag; products tagged for every skin type also match.</param>
/// <param name="Brand">Part of a brand's name or its exact slug.</param>
/// <param name="Origin">Part of a brand's country of origin.</param>
/// <param name="MinPrice">Against the lowest price a customer could buy the product at.</param>
/// <param name="MaxPrice">Against the lowest price a customer could buy the product at.</param>
public sealed record ChatProductQuery(
    IReadOnlyList<string> Keywords,
    string? Category,
    string? SkinType,
    string? Brand,
    string? Origin,
    decimal? MinPrice,
    decimal? MaxPrice,
    IReadOnlyCollection<string> ExcludeIds,
    int MaxCandidates);

/// <summary>A variant a customer can buy right now.</summary>
public sealed record ChatVariantFact(string Id, string? ShadeEn, string? ShadeAr, string? Size, decimal Price);

/// <summary>
/// A product exactly as the catalogue holds it and as the model may be told about it: only purchasable variants, the
/// stored ingredient text as written (never an inferred list), the stored prices.
/// </summary>
public sealed record ChatProductFact(
    string Id,
    string NameEn,
    string NameAr,
    string Brand,
    string BrandOrigin,
    string CategorySlug,
    string? SubCategory,
    decimal Price,
    decimal? OriginalPrice,
    decimal Rating,
    int ReviewsCount,
    IReadOnlyList<string> SkinTypes,
    string DescriptionEn,
    string DescriptionAr,
    string IngredientsEn,
    string IngredientsAr,
    string HowToUseEn,
    string HowToUseAr,
    bool IsBestSeller,
    int TotalStock,
    IReadOnlyList<ChatVariantFact> Variants);

public sealed record ChatBrandFact(string Name, string Origin, int ProductCount);

/// <summary>The assistant's read-only window onto the catalogue. There is no write method, here or anywhere the model can reach.</summary>
public interface IChatCatalog
{
    Task<IReadOnlyList<ChatProductFact>> SearchAsync(ChatProductQuery query, CancellationToken cancellationToken = default);

    /// <summary>The requested products that are published and purchasable, in the order requested; the others are simply absent.</summary>
    Task<IReadOnlyList<ChatProductFact>> GetAvailableAsync(
        IReadOnlyCollection<string> productIds, CancellationToken cancellationToken = default);

    /// <summary>Brands with at least one purchasable product.</summary>
    Task<IReadOnlyList<ChatBrandFact>> ListBrandsAsync(CancellationToken cancellationToken = default);
}
