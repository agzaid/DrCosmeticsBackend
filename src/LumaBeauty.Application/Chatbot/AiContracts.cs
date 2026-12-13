namespace LumaBeauty.Application.Chatbot;

// The provider abstraction. Everything the assistant needs from a language model fits in one call: a system prompt, the
// conversation so far (including the tool calls the model made and what they returned), the tools it may call, and a cap
// on what it may write. An adapter for a vendor's protocol turns that into the vendor's request and the answer back; no
// vendor's vocabulary leaks out of the adapter, so the provider or model is a configuration choice.

public enum AiRole
{
    User,
    Assistant,

    /// <summary>The result of a tool call the assistant made; <see cref="AiMessage.ToolCallId"/> says which.</summary>
    Tool
}

/// <param name="ArgumentsJson">The arguments the model chose, as the JSON text it produced. Treated as untrusted input.</param>
/// <param name="ProviderData">
/// Opaque data the provider attached to this call and requires back verbatim on the next round (Gemini 3's
/// <c>extra_content</c>, which carries a thought signature). The application never interprets it; the adapter that read it
/// is the only one that writes it back, so no vendor's vocabulary escapes the adapter.
/// </param>
public sealed record AiToolCall(string Id, string Name, string ArgumentsJson, string? ProviderData = null);

public sealed record AiMessage(
    AiRole Role,
    string? Text = null,
    IReadOnlyList<AiToolCall>? ToolCalls = null,
    string? ToolCallId = null,
    string? ToolName = null)
{
    public static AiMessage User(string text) => new(AiRole.User, text);

    public static AiMessage Assistant(string? text, IReadOnlyList<AiToolCall>? toolCalls = null) =>
        new(AiRole.Assistant, text, toolCalls);

    public static AiMessage ToolResult(AiToolCall call, string resultJson) =>
        new(AiRole.Tool, resultJson, null, call.Id, call.Name);
}

/// <param name="ParametersJsonSchema">A JSON Schema object describing the arguments.</param>
public sealed record AiToolDefinition(string Name, string Description, string ParametersJsonSchema);

/// <param name="Provider">The configured provider's key (<c>openai</c>, <c>anthropic</c>, ...).</param>
/// <param name="AllowToolCalls">
/// False on the last round of a turn: the tools stay declared (a protocol may insist on that while the conversation
/// holds tool results) but the model is told not to call them and must answer in text.
/// </param>
public sealed record AiChatRequest(
    string Provider,
    string Model,
    string SystemPrompt,
    IReadOnlyList<AiMessage> Messages,
    IReadOnlyList<AiToolDefinition> Tools,
    int MaxOutputTokens,
    bool AllowToolCalls = true);

public readonly record struct AiUsage(int InputTokens, int OutputTokens)
{
    public static AiUsage None => default;

    public int Total => InputTokens + OutputTokens;

    public static AiUsage operator +(AiUsage left, AiUsage right) =>
        new(left.InputTokens + right.InputTokens, left.OutputTokens + right.OutputTokens);
}

/// <param name="Text">What the model wrote, if anything.</param>
/// <param name="ToolCalls">The tools it wants run before it can answer; empty when it has answered.</param>
public sealed record AiChatResponse(string? Text, IReadOnlyList<AiToolCall> ToolCalls, AiUsage Usage);

/// <summary>Why a provider could not answer. None of these carries text a customer should see.</summary>
public enum AiFailure
{
    /// <summary>No such provider, no key, or an unusable address: an administrator has to fix the configuration.</summary>
    NotConfigured,

    /// <summary>The provider refused the key.</summary>
    Authentication,

    /// <summary>The provider is rate limiting or out of quota.</summary>
    RateLimited,

    Timeout,

    /// <summary>A network failure or a 5xx answer.</summary>
    Unavailable,

    /// <summary>An answer that was not the protocol's (not JSON, no choices, an impossible shape).</summary>
    BadResponse,

    /// <summary>The model declined to answer (a content filter).</summary>
    Refused
}

/// <summary>
/// A call to the provider failed. The message names the failure and the status code, never the provider's own error text
/// (which can echo parts of a credential) and never anything the customer wrote.
/// </summary>
public sealed class AiProviderException : Exception
{
    public AiProviderException(AiFailure failure, string message, int? httpStatus = null, Exception? inner = null)
        : base(message, inner)
    {
        Failure = failure;
        HttpStatus = httpStatus;
    }

    public AiFailure Failure { get; }

    public int? HttpStatus { get; }
}

/// <summary>The one door to a language model. Implemented once per protocol in Infrastructure; chosen by configuration.</summary>
public interface IAiChatClient
{
    /// <exception cref="AiProviderException">The provider could not answer.</exception>
    Task<AiChatResponse> CompleteAsync(AiChatRequest request, CancellationToken cancellationToken = default);
}
