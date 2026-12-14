using System.Diagnostics;
using System.Net;
using System.Text.Json;
using LumaBeauty.Application.Chatbot;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LumaBeauty.Infrastructure.Chatbot;

/// <summary>What one vendor's protocol looks like: how to ask, and how to read the answer.</summary>
internal interface IAiProtocol
{
    HttpRequestMessage BuildRequest(ChatProviderOptions provider, AiChatRequest request);

    /// <exception cref="JsonException">The body is not the protocol's.</exception>
    AiChatResponse ParseResponse(string body);
}

/// <summary>
/// The one implementation of <see cref="IAiChatClient"/>: picks the protocol the configured provider speaks, makes the call,
/// and turns every way it can go wrong into an <see cref="AiProviderException"/> that names the failure and the status code
/// and nothing else. A provider's own error text is never copied into an exception or a log (an authentication error
/// can quote part of the key it refused), and neither is anything the customer wrote.
/// <para>
/// The client never follows a redirect (a header that carries a key must not be re-sent to a host the provider did not
/// name), reads at most <see cref="MaxResponseBytes"/> of an answer, and retries once, and only, when the connection failed
/// or the provider answered 502, 503 or 504.
/// </para>
/// </summary>
public sealed class AiChatClient : IAiChatClient
{
    public const string HttpClientName = "chatbot-provider";

    private const int MaxResponseBytes = 2 * 1024 * 1024;
    private const int Attempts = 2;

    private readonly IHttpClientFactory _http;
    private readonly IOptionsMonitor<ChatbotOptions> _options;
    private readonly ILogger<AiChatClient> _logger;

    public AiChatClient(
        IHttpClientFactory http, IOptionsMonitor<ChatbotOptions> options, ILogger<AiChatClient> logger)
    {
        _http = http;
        _options = options;
        _logger = logger;
    }

    public async Task<AiChatResponse> CompleteAsync(AiChatRequest request, CancellationToken cancellationToken = default)
    {
        var (provider, protocol) = Resolve(request.Provider);
        var timeout = TimeSpan.FromSeconds(Math.Clamp(provider.TimeoutSeconds, 5, 300));
        var clock = Stopwatch.StartNew();

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var call = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                call.CancelAfter(timeout);

                using var message = protocol.BuildRequest(provider, request);
                using var response = await _http.CreateClient(HttpClientName)
                    .SendAsync(message, HttpCompletionOption.ResponseHeadersRead, call.Token);

                var status = (int)response.StatusCode;
                if (!response.IsSuccessStatusCode)
                {
                    var body = await ReadBodyAsync(response, call.Token);
                    var failure = Classify(response.StatusCode);
                    _logger.LogWarning(
                        "AI provider {Provider} answered HTTP {Status} ({ErrorType}) to a request for model {Model}.",
                        request.Provider, status, ErrorTypeOf(body) ?? "no error type", request.Model);

                    if (attempt < Attempts && status is 502 or 503 or 504)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(400), cancellationToken);
                        continue;
                    }

                    throw new AiProviderException(failure, $"The provider answered HTTP {status}.", status);
                }

                var answer = protocol.ParseResponse(await ReadBodyAsync(response, call.Token));
                _logger.LogInformation(
                    "AI call to {Provider}/{Model}: {InputTokens} tokens in, {OutputTokens} out, {Milliseconds} ms, {ToolCalls} tool call(s).",
                    request.Provider, request.Model, answer.Usage.InputTokens, answer.Usage.OutputTokens,
                    clock.ElapsedMilliseconds, answer.ToolCalls.Count);
                return answer;
            }
            catch (AiProviderException)
            {
                throw;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning("AI provider {Provider} did not answer within {Seconds} s.", request.Provider, timeout.TotalSeconds);
                throw new AiProviderException(AiFailure.Timeout, "The provider did not answer in time.");
            }
            catch (HttpRequestException exception)
            {
                _logger.LogWarning(
                    "AI provider {Provider} could not be reached ({Reason}).", request.Provider, exception.HttpRequestError);

                if (attempt < Attempts)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(400), cancellationToken);
                    continue;
                }

                throw new AiProviderException(AiFailure.Unavailable, "The provider could not be reached.", inner: exception);
            }
            catch (JsonException exception)
            {
                _logger.LogWarning("AI provider {Provider} answered with a body that was not the expected format.", request.Provider);
                throw new AiProviderException(AiFailure.BadResponse, "The provider's answer was not in the expected format.", inner: exception);
            }
        }
    }

    private (ChatProviderOptions Provider, IAiProtocol Protocol) Resolve(string providerKey)
    {
        var options = _options.CurrentValue;
        ChatProviderOptions? provider = null;
        foreach (var entry in options.Providers)
        {
            if (string.Equals(entry.Key, providerKey, StringComparison.OrdinalIgnoreCase))
            {
                provider = entry.Value;
                break;
            }
        }

        if (provider is null
            || string.IsNullOrWhiteSpace(provider.ApiKey)
            || !Uri.TryCreate(provider.BaseUrl?.Trim(), UriKind.Absolute, out _))
        {
            throw new AiProviderException(AiFailure.NotConfigured, "The provider is not configured.");
        }

        IAiProtocol protocol = provider.Kind switch
        {
            ChatProviderOptions.OpenAiCompatible => OpenAiCompatibleProtocol.Instance,
            ChatProviderOptions.Anthropic => AnthropicProtocol.Instance,
            _ => throw new AiProviderException(AiFailure.NotConfigured, "The provider's kind is not one this server speaks.")
        };

        return (provider, protocol);
    }

    private static AiFailure Classify(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => AiFailure.Authentication,
        HttpStatusCode.TooManyRequests => AiFailure.RateLimited,
        HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout => AiFailure.Timeout,
        >= HttpStatusCode.InternalServerError => AiFailure.Unavailable,
        _ => AiFailure.BadResponse
    };

    /// <summary>At most <see cref="MaxResponseBytes"/> of the body, as text; a longer answer is not the protocol's.</summary>
    private static async Task<string> ReadBodyAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxResponseBytes)
            {
                throw new JsonException("The response is larger than this server accepts.");
            }

            buffer.Write(chunk, 0, read);
        }

        return System.Text.Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    /// <summary>
    /// The short machine word a provider puts in an error (<c>invalid_api_key</c>, <c>rate_limit_exceeded</c>), for the log.
    /// Only a value of at most 40 letters, digits, underscores and hyphens is returned: never a sentence, which is where a
    /// provider would quote a key.
    /// </summary>
    private static string? ErrorTypeOf(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);

            // Some providers (Gemini's OpenAI-compatible endpoint) wrap the error in an array: [{"error": {...}}].
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0)
            {
                root = root[0];
            }

            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("error", out var error))
            {
                return null;
            }

            foreach (var name in new[] { "code", "type" })
            {
                if (error.ValueKind == JsonValueKind.Object
                    && error.TryGetProperty(name, out var value)
                    && value.ValueKind == JsonValueKind.String
                    && value.GetString() is { Length: > 0 and <= 40 } text
                    && text.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-'))
                {
                    return text;
                }
            }
        }
        catch (JsonException)
        {
            // Not JSON: nothing safe to report.
        }

        return null;
    }
}
