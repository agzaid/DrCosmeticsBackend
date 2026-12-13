namespace LumaBeauty.Domain.Chat;

/// <summary>
/// One anonymous visitor's use of the shopping assistant. It identifies nobody: there is no account, name, address
/// or IP address here, only a random identifier (whose secret half lives in the visitor's cookie and is stored as a hash),
/// the answers to the three short questions as canonical codes, and counters that keep the assistant's cost bounded.
/// The text of what was asked and answered is never stored.
/// </summary>
public sealed class ChatSession
{
    public Guid Id { get; set; }

    /// <summary>SHA-256 (hex) of the secret in the visitor's cookie; the secret itself is never stored.</summary>
    public string SecretHash { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; }

    /// <summary>After this moment the cookie no longer opens the session and the visitor is asked the questions again.</summary>
    public DateTime ExpiresAtUtc { get; set; }

    /// <summary>When the visitor agreed to the privacy notice, and which version of it they agreed to.</summary>
    public DateTime ConsentedAtUtc { get; set; }

    public string NoticeVersion { get; set; } = string.Empty;

    /// <summary><c>en</c> or <c>ar</c>: the language of the storefront when the session started.</summary>
    public string Language { get; set; } = "en";

    public ChatSkinType? SkinType { get; set; }
    public ChatConcern? Concern { get; set; }
    public ChatBudgetBand? BudgetBand { get; set; }

    /// <summary>The most the visitor wants to spend, in EGP: the amount typed, or the upper limit of the range chosen.</summary>
    public decimal? BudgetMaxEgp { get; set; }

    /// <summary>Messages the assistant has answered (or tried to) in this session. For the analytics only.</summary>
    public int MessageCount { get; set; }

    /// <summary>Model tokens this session has used, in and out. For the analytics only.</summary>
    public long TokensUsed { get; set; }

    /// <summary>The conversation the visitor is in, as the browser numbers it; a new one resets the conversation counters.</summary>
    public Guid? ConversationId { get; set; }

    public int ConversationMessageCount { get; set; }

    /// <summary>The start of the 24 hours the daily allowance below counts, and what has been used in them.</summary>
    public DateTime? DayWindowStartUtc { get; set; }

    public int DayMessageCount { get; set; }
    public long DayTokenCount { get; set; }

    public DateTime? LastMessageAtUtc { get; set; }

    /// <summary>
    /// Two requests of one visitor cannot both take the last place in an allowance: the second one's save finds the
    /// version changed and is refused.
    /// </summary>
    public byte[] RowVersion { get; set; } = Array.Empty<byte>();

    public List<ChatRecommendation> Recommendations { get; set; } = new();
    public List<ChatEvent> Events { get; set; } = new();
}

/// <summary>A product the assistant showed a visitor (one row per product per reply). It holds the product's id, never a name or price.</summary>
public sealed class ChatRecommendation
{
    public long Id { get; set; }
    public Guid SessionId { get; set; }

    /// <summary>
    /// The catalogue id. Deliberately no foreign key: this is a record of what was shown, and it must not block (or
    /// vanish with) the removal of a product.
    /// </summary>
    public string ProductId { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>A visitor tapped, or put in the bag, a product the assistant had recommended to them.</summary>
public sealed class ChatEvent
{
    public long Id { get; set; }
    public Guid SessionId { get; set; }
    public ChatEventType Type { get; set; }
    public string ProductId { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>
/// What the assistant used on one day, across every visitor: the figure the daily token and spending limits are checked
/// against. Non-personal; kept longer than the sessions it adds up.
/// </summary>
public sealed class ChatUsageDay
{
    public DateTime Date { get; set; }
    public int Requests { get; set; }
    public int FailedRequests { get; set; }
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }

    /// <summary>An estimate in US dollars from the configured price of the model used; zero while no price is configured.</summary>
    public decimal EstimatedCostUsd { get; set; }
}

/// <summary>
/// The one row of settings an administrator can change at runtime: whether the assistant is on, and which AI provider and
/// model answers. The provider's address and key are deployment configuration, never stored here.
/// </summary>
public sealed class ChatbotSettings
{
    public const int SingletonId = 1;

    public int Id { get; set; } = SingletonId;

    /// <summary>Off until an administrator switches it on.</summary>
    public bool Enabled { get; set; }

    /// <summary>The configured provider's key (<c>openai</c>, <c>anthropic</c>, ...); empty means the configured default.</summary>
    public string Provider { get; set; } = string.Empty;

    /// <summary>The model to ask; empty means the provider's configured default.</summary>
    public string Model { get; set; } = string.Empty;

    public DateTime UpdatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }
}
