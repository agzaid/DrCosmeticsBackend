using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LumaBeauty.Application.Chatbot;

namespace LumaBeauty.Infrastructure.Chatbot;

/// <summary>
/// The Chat Completions protocol of OpenAI, which a great many other vendors and local servers also speak: Gemini's
/// compatibility endpoint, Mistral, Groq, OpenRouter, Together, DeepSeek, Ollama, LM Studio, vLLM. The key goes in the
/// <c>Authorization</c> header only; it is never part of the address or the body.
/// </summary>
internal sealed class OpenAiCompatibleProtocol : IAiProtocol
{
    public static OpenAiCompatibleProtocol Instance { get; } = new();

    public HttpRequestMessage BuildRequest(ChatProviderOptions provider, AiChatRequest request)
    {
        var body = new JsonObject
        {
            ["model"] = request.Model,
            ["messages"] = Messages(request)
        };

        if (request.Tools.Count > 0)
        {
            body["tools"] = new JsonArray(request.Tools.Select(tool => (JsonNode?)new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = tool.Name,
                    ["description"] = tool.Description,
                    ["parameters"] = JsonNode.Parse(tool.ParametersJsonSchema)
                }
            }).ToArray());
            body["tool_choice"] = request.AllowToolCalls ? "auto" : "none";
        }

        body[provider.MaxTokensParameter == "max_completion_tokens" ? "max_completion_tokens" : "max_tokens"] =
            request.MaxOutputTokens;

        if (provider.Temperature is { } temperature)
        {
            body["temperature"] = temperature;
        }

        var message = new HttpRequestMessage(HttpMethod.Post, Endpoint.Combine(provider.BaseUrl, "chat/completions"))
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
        };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", provider.ApiKey.Trim());
        return message;
    }

    private static JsonArray Messages(AiChatRequest request)
    {
        var messages = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = request.SystemPrompt } };

        foreach (var message in request.Messages)
        {
            switch (message.Role)
            {
                case AiRole.User:
                    messages.Add(new JsonObject { ["role"] = "user", ["content"] = message.Text ?? string.Empty });
                    break;

                case AiRole.Assistant when message.ToolCalls is { Count: > 0 }:
                    messages.Add(new JsonObject
                    {
                        ["role"] = "assistant",
                        ["content"] = string.IsNullOrEmpty(message.Text) ? null : message.Text,
                        ["tool_calls"] = new JsonArray(message.ToolCalls.Select(call =>
                        {
                            var item = new JsonObject
                            {
                                ["id"] = call.Id,
                                ["type"] = "function",
                                ["function"] = new JsonObject { ["name"] = call.Name, ["arguments"] = call.ArgumentsJson }
                            };

                            // Gemini 3 hands back a thought signature with each call and refuses the next round without
                            // it; whatever a provider attached is echoed verbatim (see AiToolCall.ProviderData).
                            if (call.ProviderData is { Length: > 0 } providerData)
                            {
                                try
                                {
                                    item["extra_content"] = JsonNode.Parse(providerData);
                                }
                                catch (JsonException)
                                {
                                    // Not JSON: nothing to echo.
                                }
                            }

                            return (JsonNode?)item;
                        }).ToArray())
                    });
                    break;

                case AiRole.Assistant:
                    messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = message.Text ?? string.Empty });
                    break;

                case AiRole.Tool:
                    messages.Add(new JsonObject
                    {
                        ["role"] = "tool",
                        ["tool_call_id"] = message.ToolCallId,
                        ["content"] = message.Text ?? string.Empty
                    });
                    break;
            }
        }

        return messages;
    }

    public AiChatResponse ParseResponse(string body)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;

        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("choices", out var choices)
            || choices.ValueKind != JsonValueKind.Array
            || choices.GetArrayLength() == 0
            || !choices[0].TryGetProperty("message", out var message)
            || message.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("The answer has no choices.");
        }

        var text = ReadText(message);
        var calls = ReadToolCalls(message);

        if (string.IsNullOrWhiteSpace(text)
            && calls.Count == 0
            && choices[0].TryGetProperty("finish_reason", out var reason)
            && reason.ValueKind == JsonValueKind.String
            && reason.GetString() == "content_filter")
        {
            throw new AiProviderException(AiFailure.Refused, "The provider declined to answer.");
        }

        var usage = AiUsage.None;
        if (root.TryGetProperty("usage", out var usageElement) && usageElement.ValueKind == JsonValueKind.Object)
        {
            usage = new AiUsage(ReadInt(usageElement, "prompt_tokens"), ReadInt(usageElement, "completion_tokens"));
        }

        return new AiChatResponse(text, calls, usage);
    }

    /// <summary>The answer's text: a string, or (some servers) a list of parts.</summary>
    private static string? ReadText(JsonElement message)
    {
        if (!message.TryGetProperty("content", out var content))
        {
            return null;
        }

        switch (content.ValueKind)
        {
            case JsonValueKind.String:
                return content.GetString();

            case JsonValueKind.Array:
                var builder = new StringBuilder();
                foreach (var part in content.EnumerateArray())
                {
                    if (part.ValueKind == JsonValueKind.Object
                        && part.TryGetProperty("text", out var text)
                        && text.ValueKind == JsonValueKind.String)
                    {
                        builder.Append(text.GetString());
                    }
                }

                return builder.Length == 0 ? null : builder.ToString();

            default:
                return null;
        }
    }

    private static IReadOnlyList<AiToolCall> ReadToolCalls(JsonElement message)
    {
        var calls = new List<AiToolCall>();
        if (!message.TryGetProperty("tool_calls", out var toolCalls) || toolCalls.ValueKind != JsonValueKind.Array)
        {
            return calls;
        }

        foreach (var call in toolCalls.EnumerateArray())
        {
            if (call.ValueKind != JsonValueKind.Object
                || !call.TryGetProperty("function", out var function)
                || function.ValueKind != JsonValueKind.Object
                || !function.TryGetProperty("name", out var name)
                || name.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var id = call.TryGetProperty("id", out var idElement) && idElement.ValueKind == JsonValueKind.String
                ? idElement.GetString()
                : null;

            // Arguments are a JSON text; a few servers send the object itself.
            var arguments = "{}";
            if (function.TryGetProperty("arguments", out var args))
            {
                arguments = args.ValueKind switch
                {
                    JsonValueKind.String => args.GetString() ?? "{}",
                    JsonValueKind.Object => args.GetRawText(),
                    _ => "{}"
                };
            }

            calls.Add(new AiToolCall(
                string.IsNullOrWhiteSpace(id) ? $"call_{calls.Count + 1}" : id!,
                name.GetString()!,
                arguments,
                call.TryGetProperty("extra_content", out var extra) && extra.ValueKind == JsonValueKind.Object
                    ? extra.GetRawText()
                    : null));
        }

        return calls;
    }

    private static int ReadInt(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? Math.Max(0, number)
            : 0;
}

/// <summary>Joining a provider's base address and the path of a call, exactly once.</summary>
internal static class Endpoint
{
    public static Uri Combine(string baseUrl, string path) =>
        new(baseUrl.Trim().TrimEnd('/') + "/" + path.TrimStart('/'), UriKind.Absolute);
}
