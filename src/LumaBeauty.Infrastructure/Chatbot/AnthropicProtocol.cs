using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LumaBeauty.Application.Chatbot;

namespace LumaBeauty.Infrastructure.Chatbot;

/// <summary>
/// Anthropic's Messages API. It differs from Chat Completions in the ways that matter here: the system prompt is a field of
/// its own, a tool call is a <c>tool_use</c> block inside the assistant's message, and the results of tool calls travel
/// together in one <c>user</c> message of <c>tool_result</c> blocks. The key goes in <c>x-api-key</c> only.
/// </summary>
internal sealed class AnthropicProtocol : IAiProtocol
{
    public static AnthropicProtocol Instance { get; } = new();

    public HttpRequestMessage BuildRequest(ChatProviderOptions provider, AiChatRequest request)
    {
        var body = new JsonObject
        {
            ["model"] = request.Model,
            ["max_tokens"] = request.MaxOutputTokens,
            ["system"] = request.SystemPrompt,
            ["messages"] = Messages(request.Messages)
        };

        if (request.Tools.Count > 0)
        {
            body["tools"] = new JsonArray(request.Tools.Select(tool => (JsonNode?)new JsonObject
            {
                ["name"] = tool.Name,
                ["description"] = tool.Description,
                ["input_schema"] = JsonNode.Parse(tool.ParametersJsonSchema)
            }).ToArray());
        }

        if (provider.Temperature is { } temperature)
        {
            body["temperature"] = temperature;
        }

        var message = new HttpRequestMessage(HttpMethod.Post, Endpoint.Combine(provider.BaseUrl, "v1/messages"))
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
        };
        message.Headers.Add("x-api-key", provider.ApiKey.Trim());
        message.Headers.Add("anthropic-version", string.IsNullOrWhiteSpace(provider.AnthropicVersion) ? "2023-06-01" : provider.AnthropicVersion.Trim());
        return message;
    }

    private static JsonArray Messages(IReadOnlyList<AiMessage> messages)
    {
        var result = new JsonArray();
        JsonArray? pendingToolResults = null;

        void FlushToolResults()
        {
            if (pendingToolResults is not null)
            {
                result.Add(new JsonObject { ["role"] = "user", ["content"] = pendingToolResults });
                pendingToolResults = null;
            }
        }

        foreach (var message in messages)
        {
            if (message.Role == AiRole.Tool)
            {
                // Consecutive results answer one assistant message's tool_use blocks: they are one user message.
                pendingToolResults ??= new JsonArray();
                pendingToolResults.Add(new JsonObject
                {
                    ["type"] = "tool_result",
                    ["tool_use_id"] = message.ToolCallId,
                    ["content"] = message.Text ?? string.Empty
                });
                continue;
            }

            FlushToolResults();

            if (message.Role == AiRole.User)
            {
                result.Add(new JsonObject { ["role"] = "user", ["content"] = message.Text ?? string.Empty });
                continue;
            }

            var blocks = new JsonArray();
            if (!string.IsNullOrEmpty(message.Text))
            {
                blocks.Add(new JsonObject { ["type"] = "text", ["text"] = message.Text });
            }

            foreach (var call in message.ToolCalls ?? [])
            {
                blocks.Add(new JsonObject
                {
                    ["type"] = "tool_use",
                    ["id"] = call.Id,
                    ["name"] = call.Name,
                    ["input"] = ParseArguments(call.ArgumentsJson)
                });
            }

            if (blocks.Count == 0)
            {
                blocks.Add(new JsonObject { ["type"] = "text", ["text"] = "(no text)" });
            }

            result.Add(new JsonObject { ["role"] = "assistant", ["content"] = blocks });
        }

        FlushToolResults();
        return result;
    }

    /// <summary>The model's arguments as an object; anything that is not one becomes an empty object rather than a malformed request.</summary>
    private static JsonNode ParseArguments(string json)
    {
        try
        {
            return JsonNode.Parse(json) is JsonObject parsed ? parsed : new JsonObject();
        }
        catch (JsonException)
        {
            return new JsonObject();
        }
    }

    public AiChatResponse ParseResponse(string body)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;

        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("content", out var content)
            || content.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("The answer has no content.");
        }

        var text = new StringBuilder();
        var calls = new List<AiToolCall>();

        foreach (var block in content.EnumerateArray())
        {
            if (block.ValueKind != JsonValueKind.Object
                || !block.TryGetProperty("type", out var type)
                || type.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            switch (type.GetString())
            {
                case "text" when block.TryGetProperty("text", out var piece) && piece.ValueKind == JsonValueKind.String:
                    text.Append(piece.GetString());
                    break;

                case "tool_use" when block.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String:
                    var id = block.TryGetProperty("id", out var idElement) && idElement.ValueKind == JsonValueKind.String
                        ? idElement.GetString()
                        : null;
                    var input = block.TryGetProperty("input", out var inputElement) && inputElement.ValueKind == JsonValueKind.Object
                        ? inputElement.GetRawText()
                        : "{}";
                    calls.Add(new AiToolCall(string.IsNullOrWhiteSpace(id) ? $"call_{calls.Count + 1}" : id!, name.GetString()!, input));
                    break;
            }
        }

        if (text.Length == 0
            && calls.Count == 0
            && root.TryGetProperty("stop_reason", out var stop)
            && stop.ValueKind == JsonValueKind.String
            && stop.GetString() == "refusal")
        {
            throw new AiProviderException(AiFailure.Refused, "The provider declined to answer.");
        }

        var usage = AiUsage.None;
        if (root.TryGetProperty("usage", out var usageElement) && usageElement.ValueKind == JsonValueKind.Object)
        {
            usage = new AiUsage(ReadInt(usageElement, "input_tokens"), ReadInt(usageElement, "output_tokens"));
        }

        return new AiChatResponse(text.Length == 0 ? null : text.ToString(), calls, usage);
    }

    private static int ReadInt(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? Math.Max(0, number)
            : 0;
}
