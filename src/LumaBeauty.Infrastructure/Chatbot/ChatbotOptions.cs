namespace LumaBeauty.Infrastructure.Chatbot;

/// <summary>
/// The <c>Chatbot</c> configuration section: which AI providers exist, how to reach them, and the limits that bound the
/// assistant's cost. Read through <c>IOptionsMonitor</c>, so a change to the file applies without a restart.
/// <para>
/// <b>API keys never belong in <c>appsettings.json</c></b> (it is committed and published): set
/// <c>Chatbot:Providers:&lt;key&gt;:ApiKey</c> as a user secret in development and as an environment variable or the
/// untracked <c>appsettings.Production.json</c> on the server. The administration page can pick a provider and a model, but
/// can neither read a key nor change an address, so a change there cannot send a key anywhere.
/// </para>
/// </summary>
public sealed class ChatbotOptions
{
    public const string SectionName = "Chatbot";

    /// <summary>The provider used until an administrator chooses one: a key of <see cref="Providers"/>.</summary>
    public string Provider { get; set; } = "openai";

    /// <summary>How long a visitor's cookie, and with it the session, lasts.</summary>
    public int SessionDays { get; set; } = 30;

    /// <summary>
    /// How long the administrator's switch is remembered between reads of the database. Saving on the settings page
    /// applies at once whatever this says; it only bounds how late another server of a farm notices.
    /// </summary>
    public int SettingsCacheSeconds { get; set; } = 15;

    public ChatLimitOptions Limits { get; set; } = new();

    public Dictionary<string, ChatProviderOptions> Providers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>The same limits as <c>ChatLimits</c>, bound from configuration; the runtime clamps each to a sane range.</summary>
public sealed class ChatLimitOptions
{
    public int MaxMessageLength { get; set; } = 500;
    public int MaxHistoryMessages { get; set; } = 12;
    public int MaxHistoryMessageLength { get; set; } = 1000;
    public int MaxConversationMessages { get; set; } = 30;
    public int MaxMessagesPerDay { get; set; } = 60;
    public int MinSecondsBetweenMessages { get; set; } = 2;
    public long MaxTokensPerSessionPerDay { get; set; } = 60_000;
    public long DailyTokenLimit { get; set; } = 2_000_000;
    public decimal DailySpendLimitUsd { get; set; } = 5m;
    public int MaxOutputTokens { get; set; } = 700;
    public int MaxToolRounds { get; set; } = 4;
    public int MaxToolCallsPerRound { get; set; } = 4;
    public int TurnTimeoutSeconds { get; set; } = 45;
}

/// <summary>One AI provider the deployment offers.</summary>
public sealed class ChatProviderOptions
{
    public const string OpenAiCompatible = "OpenAiCompatible";
    public const string Anthropic = "Anthropic";

    public string? DisplayName { get; set; }

    /// <summary>
    /// The wire protocol: <c>OpenAiCompatible</c> (OpenAI itself, and the many vendors and local servers that copy its
    /// Chat Completions API: Gemini's compatibility endpoint, Mistral, Groq, OpenRouter, Ollama, ...) or <c>Anthropic</c>.
    /// </summary>
    public string Kind { get; set; } = OpenAiCompatible;

    /// <summary>The provider's API address, without the path of the call (<c>https://api.openai.com/v1</c>).</summary>
    public string BaseUrl { get; set; } = string.Empty;

    /// <summary>The key. Secret: see the remarks on <see cref="ChatbotOptions"/>. Empty means the provider cannot be used.</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>The model used when the administrator has not chosen one.</summary>
    public string DefaultModel { get; set; } = string.Empty;

    /// <summary>What a million tokens cost for a model with no price of its own below. Both prices or neither.</summary>
    public decimal? InputUsdPerMillionTokens { get; set; }

    public decimal? OutputUsdPerMillionTokens { get; set; }

    /// <summary>Models with their own prices, keyed by model name. Also what the administration page suggests.</summary>
    public Dictionary<string, ChatModelOptions> Models { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The name of the request field that caps the answer's length (<c>OpenAiCompatible</c> only): newer OpenAI models
    /// insist on <c>max_completion_tokens</c>, most other servers on <c>max_tokens</c>.
    /// </summary>
    public string MaxTokensParameter { get; set; } = "max_tokens";

    /// <summary>Sampling temperature; null leaves it out (some models accept only their default). Low keeps answers factual.</summary>
    public double? Temperature { get; set; } = 0.3;

    /// <summary>The time one call to the provider may take.</summary>
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>The <c>anthropic-version</c> header (<c>Anthropic</c> only).</summary>
    public string AnthropicVersion { get; set; } = "2023-06-01";
}

public sealed class ChatModelOptions
{
    public decimal? InputUsdPerMillionTokens { get; set; }
    public decimal? OutputUsdPerMillionTokens { get; set; }
}
