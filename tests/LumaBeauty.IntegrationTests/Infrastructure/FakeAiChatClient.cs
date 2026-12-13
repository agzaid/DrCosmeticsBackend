using System.Text.Json;
using LumaBeauty.Application.Chatbot;

namespace LumaBeauty.IntegrationTests.Infrastructure;

/// <summary>
/// The AI provider, scripted: no test ever reaches a real model. It records every request the application makes (so a test can
/// read exactly what a model would have been sent, system prompt and tool results included) and answers from a script.
/// <para>
/// A script is either a fixed <see cref="Sequence"/> of answers (the model's first call gets the first, and so on; a call
/// beyond the end gets a plain "OK"), or a <see cref="Respond"/> function of the request, for behaviour that depends on what
/// the model was asked. <see cref="FailWith"/> makes the next call throw the way an adapter does when a provider fails.
/// </para>
/// </summary>
public sealed class FakeAiChatClient : IAiChatClient
{
    private readonly object _gate = new();
    private readonly List<AiChatRequest> _requests = new();
    private Queue<AiChatResponse> _queue = new();
    private Func<AiChatRequest, AiChatResponse>? _respond;
    private AiProviderException? _failure;
    private TimeSpan _delay = TimeSpan.Zero;

    /// <summary>Every request received since the last <see cref="Reset"/>, in order.</summary>
    public IReadOnlyList<AiChatRequest> Requests
    {
        get
        {
            lock (_gate)
            {
                return _requests.ToList();
            }
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _requests.Clear();
            _queue = new Queue<AiChatResponse>();
            _respond = null;
            _failure = null;
            _delay = TimeSpan.Zero;
        }
    }

    /// <summary>The next calls are answered with these, in order.</summary>
    public void Sequence(params AiChatResponse[] answers)
    {
        lock (_gate)
        {
            _respond = null;
            _queue = new Queue<AiChatResponse>(answers);
        }
    }

    /// <summary>Every call is answered by this function of the request.</summary>
    public void Respond(Func<AiChatRequest, AiChatResponse> respond)
    {
        lock (_gate)
        {
            _queue.Clear();
            _respond = respond;
        }
    }

    /// <summary>The next call (once) throws as a failing provider would.</summary>
    public void FailWith(AiFailure failure, int? httpStatus = null)
    {
        lock (_gate)
        {
            _failure = new AiProviderException(failure, "scripted failure", httpStatus);
        }
    }

    /// <summary>Every call takes this long, so a test can hold a turn open.</summary>
    public void Delay(TimeSpan delay)
    {
        lock (_gate)
        {
            _delay = delay;
        }
    }

    public async Task<AiChatResponse> CompleteAsync(AiChatRequest request, CancellationToken cancellationToken = default)
    {
        TimeSpan delay;
        lock (_gate)
        {
            _requests.Add(request);
            delay = _delay;
        }

        if (delay > TimeSpan.Zero)
        {
            await Task.Delay(delay, cancellationToken);
        }

        lock (_gate)
        {
            if (_failure is { } failure)
            {
                _failure = null;
                throw failure;
            }

            if (_respond is { } respond)
            {
                return respond(request);
            }

            return _queue.Count > 0 ? _queue.Dequeue() : Say("OK");
        }
    }

    // ---- Building answers ------------------------------------------------------------------------------------------

    public static AiChatResponse Say(string text, int inputTokens = 100, int outputTokens = 20) =>
        new(text, [], new AiUsage(inputTokens, outputTokens));

    /// <summary>The model asks for tools; <paramref name="arguments"/> is serialised as the JSON text a provider would send.</summary>
    public static AiChatResponse Call(string tool, object arguments, int inputTokens = 100, int outputTokens = 20) =>
        Calls([(tool, arguments)], inputTokens, outputTokens);

    public static AiChatResponse Calls((string Tool, object Arguments)[] calls, int inputTokens = 100, int outputTokens = 20) =>
        new(
            null,
            calls.Select((call, index) => new AiToolCall(
                $"call_{index + 1}", call.Tool, JsonSerializer.Serialize(call.Arguments))).ToList(),
            new AiUsage(inputTokens, outputTokens));

    /// <summary>The model's call of a tool with arguments that are not JSON, as a badly behaved model might send.</summary>
    public static AiChatResponse RawCall(string tool, string rawArguments) =>
        new(null, [new AiToolCall("call_1", tool, rawArguments)], new AiUsage(100, 20));

    // ---- Reading what was sent -------------------------------------------------------------------------------------

    /// <summary>The text of every tool result the model was given in a request, by tool name.</summary>
    public static IReadOnlyList<(string Tool, string Json)> ToolResults(AiChatRequest request) =>
        request.Messages
            .Where(message => message.Role == AiRole.Tool)
            .Select(message => (message.ToolName ?? string.Empty, message.Text ?? string.Empty))
            .ToList();

    /// <summary>The last thing a customer said in a request.</summary>
    public static string LastUserText(AiChatRequest request) =>
        request.Messages.LastOrDefault(message => message.Role == AiRole.User)?.Text ?? string.Empty;
}
