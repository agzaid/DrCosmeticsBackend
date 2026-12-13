using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using LumaBeauty.Application.Chatbot;
using LumaBeauty.Infrastructure.Chatbot;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LumaBeauty.UnitTests;

/// <summary>
/// The two provider protocols, through the real <see cref="AiChatClient"/> and a recording HTTP handler: what goes on the
/// wire, how an answer is read, and how each refusal becomes a failure — with the key kept out of every message and log.
/// </summary>
public sealed class ChatProviderTests
{
    private const string Key = "sk-test-key-that-must-never-be-logged-0123456789";

    private sealed record Sent(string Method, string Url, string Body, IReadOnlyDictionary<string, string> Headers);

    /// <summary>Answers from a queue, and remembers what it was asked.</summary>
    private sealed class Handler : HttpMessageHandler
    {
        private readonly Queue<Func<HttpResponseMessage>> _answers = new();

        public List<Sent> Requests { get; } = new();

        public Handler Answer(HttpStatusCode status, string body) => Answer(() => new HttpResponseMessage(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        });

        public Handler Answer(Func<HttpResponseMessage> answer)
        {
            _answers.Enqueue(answer);
            return this;
        }

        public Handler Throw(HttpRequestException exception)
        {
            _answers.Enqueue(() => throw exception);
            return this;
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            var headers = request.Headers.Concat(request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>()).ToDictionary(
                header => header.Key, header => string.Join(",", header.Value), StringComparer.OrdinalIgnoreCase);
            Requests.Add(new Sent(request.Method.Method, request.RequestUri!.ToString(), body, headers));

            if (_answers.Count == 0)
            {
                throw new InvalidOperationException("The handler was not scripted for this call.");
            }

            return _answers.Dequeue()();
        }
    }

    private sealed class Factory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class Monitor(ChatbotOptions options) : IOptionsMonitor<ChatbotOptions>
    {
        public ChatbotOptions CurrentValue { get; } = options;

        public ChatbotOptions Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<ChatbotOptions, string?> listener) => null;
    }

    private sealed class Captured : ILogger<AiChatClient>
    {
        public List<string> Lines { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception) + (exception is null ? string.Empty : " " + exception.Message));
    }

    private static ChatbotOptions Options(string providerKey, string kind, string baseUrl, string apiKey = Key)
    {
        var options = new ChatbotOptions { Provider = providerKey };
        options.Providers[providerKey] = new ChatProviderOptions
        {
            Kind = kind,
            BaseUrl = baseUrl,
            ApiKey = apiKey,
            DefaultModel = "test-model",
            InputUsdPerMillionTokens = 1,
            OutputUsdPerMillionTokens = 2,
            Temperature = 0.3
        };
        return options;
    }

    private static AiChatRequest Request(string provider, bool allowTools = true) => new(
        provider,
        "test-model",
        "SYSTEM PROMPT",
        [AiMessage.User("Which cleanser?")],
        [
            new AiToolDefinition(
                "search_products",
                "Find products.",
                """{"type":"object","properties":{"keywords":{"type":"array","items":{"type":"string"}}}}""")
        ],
        MaxOutputTokens: 400,
        AllowToolCalls: allowTools);

    private static (AiChatClient Client, Handler Handler, Captured Log) Build(ChatbotOptions options)
    {
        var handler = new Handler();
        var log = new Captured();
        var client = new AiChatClient(
            new Factory(new HttpClient(handler) { BaseAddress = new Uri("http://ignored.test") }),
            new Monitor(options),
            log);
        return (client, handler, log);
    }

    [Fact]
    public async Task An_openai_compatible_call_carries_the_protocol_the_servers_expect()
    {
        var (client, handler, _) = Build(Options("openai", ChatProviderOptions.OpenAiCompatible, "https://ai.example.test/v1"));
        handler.Answer(HttpStatusCode.OK, """
            {"choices":[{"message":{"content":"Try this one.",
              "tool_calls":[{"id":"call-1","type":"function","function":{"name":"search_products","arguments":"{\"keywords\":[\"cleanser\"]}"}}]},
              "finish_reason":"tool_calls"}],
             "usage":{"prompt_tokens":120,"completion_tokens":30}}
            """);

        var answer = await client.CompleteAsync(Request("openai"));

        var sent = Assert.Single(handler.Requests);
        Assert.Equal("POST", sent.Method);
        Assert.Equal("https://ai.example.test/v1/chat/completions", sent.Url);
        Assert.Equal($"Bearer {Key}", sent.Headers["Authorization"]);
        Assert.DoesNotContain(Key, sent.Url);
        Assert.DoesNotContain(Key, sent.Body);

        var body = JsonNode.Parse(sent.Body)!;
        Assert.Equal("test-model", body["model"]!.GetValue<string>());
        Assert.Equal(400, body["max_tokens"]!.GetValue<int>());
        Assert.Equal("auto", body["tool_choice"]!.GetValue<string>());
        Assert.Equal("search_products", body["tools"]![0]!["function"]!["name"]!.GetValue<string>());
        Assert.Equal(0.3, body["temperature"]!.GetValue<double>());

        var messages = body["messages"]!.AsArray();
        Assert.Equal("system", messages[0]!["role"]!.GetValue<string>());
        Assert.Equal("SYSTEM PROMPT", messages[0]!["content"]!.GetValue<string>());
        Assert.Equal("user", messages[1]!["role"]!.GetValue<string>());

        Assert.Equal("Try this one.", answer.Text);
        var call = Assert.Single(answer.ToolCalls);
        Assert.Equal("search_products", call.Name);
        Assert.Equal("call-1", call.Id);
        Assert.Equal("cleanser", JsonNode.Parse(call.ArgumentsJson)!["keywords"]![0]!.GetValue<string>());
        Assert.Equal(new AiUsage(120, 30), answer.Usage);
    }

    [Fact]
    public async Task A_final_round_tells_the_model_it_may_not_call_a_tool()
    {
        var (client, handler, _) = Build(Options("openai", ChatProviderOptions.OpenAiCompatible, "https://ai.example.test/v1"));
        handler.Answer(HttpStatusCode.OK, """{"choices":[{"message":{"content":"Done."}}]}""");

        await client.CompleteAsync(Request("openai", allowTools: false));

        Assert.Equal("none", JsonNode.Parse(handler.Requests[0].Body)!["tool_choice"]!.GetValue<string>());
    }

    [Fact]
    public async Task An_anthropic_call_uses_its_own_headers_and_gathers_tool_results_into_one_user_turn()
    {
        var (client, handler, _) = Build(Options("anthropic", ChatProviderOptions.Anthropic, "https://api.anthropic.test"));
        handler.Answer(HttpStatusCode.OK, """
            {"content":[{"type":"text","text":"Here it is."},{"type":"tool_use","id":"tu-2","name":"show_products",
              "input":{"product_ids":["cream-1"]}}],
             "usage":{"input_tokens":90,"output_tokens":12}}
            """);

        var call1 = new AiToolCall("tu-1", "search_products", """{"keywords":["cream"]}""");
        var call2 = new AiToolCall("tu-1b", "list_brands", "{}");
        var request = new AiChatRequest(
            "anthropic",
            "test-model",
            "SYSTEM PROMPT",
            [
                AiMessage.User("Which cream?"),
                AiMessage.Assistant(null, [call1, call2]),
                AiMessage.ToolResult(call1, """{"products":[]}"""),
                AiMessage.ToolResult(call2, """{"brands":[]}""")
            ],
            [new AiToolDefinition("show_products", "Show.", """{"type":"object"}""")],
            MaxOutputTokens: 400);

        var answer = await client.CompleteAsync(request);

        var sent = Assert.Single(handler.Requests);
        Assert.Equal("https://api.anthropic.test/v1/messages", sent.Url);
        Assert.Equal(Key, sent.Headers["x-api-key"]);
        Assert.Equal("2023-06-01", sent.Headers["anthropic-version"]);
        Assert.False(sent.Headers.ContainsKey("Authorization"));

        var body = JsonNode.Parse(sent.Body)!;
        Assert.Equal("SYSTEM PROMPT", body["system"]!.GetValue<string>());
        Assert.Equal("object", body["tools"]![0]!["input_schema"]!["type"]!.GetValue<string>());

        var messages = body["messages"]!.AsArray();
        Assert.Equal(3, messages.Count);
        Assert.Equal("user", messages[0]!["role"]!.GetValue<string>());
        Assert.Equal("assistant", messages[1]!["role"]!.GetValue<string>());
        Assert.Equal(2, messages[1]!["content"]!.AsArray().Count);

        // Both results answer the one assistant turn, so they travel as ONE user message of two tool_result blocks.
        Assert.Equal("user", messages[2]!["role"]!.GetValue<string>());
        var blocks = messages[2]!["content"]!.AsArray();
        Assert.Equal(2, blocks.Count);
        Assert.Equal("tool_result", blocks[0]!["type"]!.GetValue<string>());
        Assert.Equal("tu-1", blocks[0]!["tool_use_id"]!.GetValue<string>());

        Assert.Equal("Here it is.", answer.Text);
        var call = Assert.Single(answer.ToolCalls);
        Assert.Equal("show_products", call.Name);
        Assert.Equal("cream-1", JsonNode.Parse(call.ArgumentsJson)!["product_ids"]![0]!.GetValue<string>());
        Assert.Equal(new AiUsage(90, 12), answer.Usage);
    }

    [Fact]
    public async Task A_providers_opaque_tool_data_is_echoed_back_on_the_next_round()
    {
        var (client, handler, _) = Build(Options("gemini", ChatProviderOptions.OpenAiCompatible, "https://generativelanguage.test/v1beta/openai"));
        handler.Answer(HttpStatusCode.OK, """
            {"choices":[{"message":{"role":"assistant","tool_calls":[{"extra_content":{"google":{"thought_signature":"sig-abc"}},
              "function":{"arguments":"{\"keywords\":[\"cleanser\"]}","name":"search_products"},"id":"call_1","type":"function"}]}}]}
            """);

        var answer = await client.CompleteAsync(Request("gemini"));
        var call = Assert.Single(answer.ToolCalls);
        Assert.Equal("""{"google":{"thought_signature":"sig-abc"}}""", call.ProviderData);

        // The round that carries the result repeats what the provider attached, or Gemini 3 refuses it.
        handler.Answer(HttpStatusCode.OK, """{"choices":[{"message":{"content":"Try this."}}]}""");
        await client.CompleteAsync(new AiChatRequest(
            "gemini",
            "test-model",
            "SYSTEM PROMPT",
            [
                AiMessage.User("Which cleanser?"),
                AiMessage.Assistant(null, [call]),
                AiMessage.ToolResult(call, """{"count":1}""")
            ],
            [],
            MaxOutputTokens: 200));

        var assistant = JsonNode.Parse(handler.Requests[1].Body)!["messages"]!.AsArray()[2]!;
        Assert.Equal("assistant", assistant["role"]!.GetValue<string>());
        Assert.Equal(
            "sig-abc",
            assistant["tool_calls"]![0]!["extra_content"]!["google"]!["thought_signature"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_call_with_nothing_attached_carries_no_extra_field()
    {
        var (client, handler, _) = Build(Options("openai", ChatProviderOptions.OpenAiCompatible, "https://ai.example.test/v1"));
        handler.Answer(HttpStatusCode.OK, """
            {"choices":[{"message":{"tool_calls":[{"id":"call-1","type":"function","function":{"name":"search_products","arguments":"{}"}}]}}]}
            """);

        var answer = await client.CompleteAsync(Request("openai"));
        Assert.Null(answer.ToolCalls[0].ProviderData);

        handler.Answer(HttpStatusCode.OK, """{"choices":[{"message":{"content":"Done."}}]}""");
        await client.CompleteAsync(new AiChatRequest(
            "openai",
            "test-model",
            "SYSTEM PROMPT",
            [AiMessage.User("q"), AiMessage.Assistant(null, answer.ToolCalls), AiMessage.ToolResult(answer.ToolCalls[0], "{}")],
            [],
            MaxOutputTokens: 100));

        var assistant = JsonNode.Parse(handler.Requests[1].Body)!["messages"]!.AsArray()[2]!;
        Assert.Null(assistant["tool_calls"]![0]!["extra_content"]);
    }

    [Theory]
    [InlineData(401, AiFailure.Authentication, 1)]
    [InlineData(429, AiFailure.RateLimited, 1)]
    [InlineData(400, AiFailure.BadResponse, 1)]
    [InlineData(500, AiFailure.Unavailable, 1)]
    [InlineData(503, AiFailure.Unavailable, 2)]
    [InlineData(502, AiFailure.Unavailable, 2)]
    public async Task A_refusal_becomes_one_failure_kind_and_only_a_gateway_error_is_retried(
        int status, AiFailure expected, int requests)
    {
        var (client, handler, _) = Build(Options("openai", ChatProviderOptions.OpenAiCompatible, "https://ai.example.test/v1"));
        handler.Answer((HttpStatusCode)status, $$"""{"error":{"message":"bad key: {{Key}}" } }""");
        if (requests == 2)
        {
            handler.Answer((HttpStatusCode)status, $$"""{"error":{"message":"bad key: {{Key}}" } }""");
        }

        var failure = await Assert.ThrowsAsync<AiProviderException>(() => client.CompleteAsync(Request("openai")));

        Assert.Equal(expected, failure.Failure);
        Assert.Equal(status, failure.HttpStatus);
        Assert.Equal(requests, handler.Requests.Count);
    }

    [Fact]
    public async Task A_provider_that_is_not_configured_is_not_called_at_all()
    {
        var (client, handler, _) = Build(Options("openai", ChatProviderOptions.OpenAiCompatible, "https://ai.example.test/v1", apiKey: string.Empty));

        var failure = await Assert.ThrowsAsync<AiProviderException>(() => client.CompleteAsync(Request("openai")));

        Assert.Equal(AiFailure.NotConfigured, failure.Failure);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task A_body_that_is_not_the_protocol_is_a_bad_response_and_a_connection_error_is_unavailable()
    {
        var (client, handler, _) = Build(Options("openai", ChatProviderOptions.OpenAiCompatible, "https://ai.example.test/v1"));
        handler.Answer(HttpStatusCode.OK, "<html>not json</html>");

        var bad = await Assert.ThrowsAsync<AiProviderException>(() => client.CompleteAsync(Request("openai")));
        Assert.Equal(AiFailure.BadResponse, bad.Failure);

        var (offline, offlineHandler, _) = Build(Options("openai", ChatProviderOptions.OpenAiCompatible, "https://ai.example.test/v1"));
        offlineHandler.Throw(new HttpRequestException("connection refused"));
        offlineHandler.Throw(new HttpRequestException("connection refused"));

        var unavailable = await Assert.ThrowsAsync<AiProviderException>(() => offline.CompleteAsync(Request("openai")));
        Assert.Equal(AiFailure.Unavailable, unavailable.Failure);
        Assert.Equal(2, offlineHandler.Requests.Count);
    }

    [Fact]
    public async Task A_refused_key_is_never_copied_into_the_exception_or_the_log()
    {
        var (client, handler, log) = Build(Options("openai", ChatProviderOptions.OpenAiCompatible, "https://ai.example.test/v1"));
        handler.Answer(HttpStatusCode.Unauthorized, $$"""{"error":{"message":"Incorrect API key provided: {{Key}}" } }""");

        var failure = await Assert.ThrowsAsync<AiProviderException>(() => client.CompleteAsync(Request("openai")));

        Assert.DoesNotContain(Key, failure.Message);
        Assert.DoesNotContain("Incorrect API key", failure.Message);
        Assert.DoesNotContain(log.Lines, line => line.Contains(Key, StringComparison.Ordinal));
        Assert.DoesNotContain(log.Lines, line => line.Contains("Incorrect API key", StringComparison.Ordinal));

        // What it does say is enough to act on: the provider, the status, and the provider's own error type.
        Assert.Contains(log.Lines, line => line.Contains("openai", StringComparison.Ordinal) && line.Contains("401", StringComparison.Ordinal));
    }
}
