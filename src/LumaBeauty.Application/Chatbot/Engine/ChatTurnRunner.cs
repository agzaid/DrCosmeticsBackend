using LumaBeauty.Application.Chatbot;

namespace LumaBeauty.Application.Chatbot.Engine;

/// <param name="Provider">The configured provider's key.</param>
/// <param name="Conversation">The messages so far, ending with the customer's new one.</param>
/// <param name="FallbackReply">What to say when the model produced nothing usable.</param>
/// <param name="FallbackReplyWithProducts">What to say when it produced nothing usable but did choose products.</param>
/// <param name="RemainingTokens">What the day's token ceiling still allows, for all visitors; null when there is none.</param>
/// <param name="RemainingSpendUsd">What the day's spending ceiling still allows; null when there is none.</param>
public sealed record ChatTurnRequest(
    string Provider,
    string Model,
    ChatPromptContext Prompt,
    IReadOnlyList<AiMessage> Conversation,
    string FallbackReply,
    string FallbackReplyWithProducts,
    long? RemainingTokens,
    decimal? RemainingSpendUsd,
    ChatPricing? Pricing);

/// <param name="Reply">Clean plain text; null only when <paramref name="Failure"/> is set.</param>
/// <param name="ProductIds">The products to put on screen: each re-verified against the catalogue in this very turn.</param>
/// <param name="Usage">What every provider call of the turn used, failed turn or not.</param>
/// <param name="Failure">Set when the provider could not answer; the usage so far still counts.</param>
public sealed record ChatTurnOutcome(
    string? Reply,
    IReadOnlyList<string> ProductIds,
    AiUsage Usage,
    int Rounds,
    int ToolCalls,
    AiFailure? Failure);

/// <summary>
/// One customer message, answered. It asks the model, runs the read-only tools the model asks for, gives it the results,
/// and repeats, for at most <see cref="ChatLimits.MaxToolRounds"/> rounds, the last of which forbids tools so that a text
/// answer is what comes back. Three things bound it: a round limit, a time limit for the whole turn, and the day's token and
/// spending ceilings, checked between rounds against what the turn itself has used so far.
/// </summary>
public sealed class ChatTurnRunner
{
    private const int MaxReplyCharacters = 1500;

    private const string FinalRoundNote =
        "\n\nTOOL CALLS ARE FINISHED for this message. Do not call any tool. Answer the customer now in plain text, "
        + "using only what the tool results above gave you.";

    private readonly IAiChatClient _client;
    private readonly ChatToolbox _toolbox;

    public ChatTurnRunner(IAiChatClient client, ChatToolbox toolbox)
    {
        _client = client;
        _toolbox = toolbox;
    }

    public async Task<ChatTurnOutcome> RunAsync(
        ChatTurnRequest request, ChatLimits limits, CancellationToken cancellationToken)
    {
        var system = ChatPromptBuilder.Build(request.Prompt);
        var messages = new List<AiMessage>(request.Conversation);
        var context = new ChatToolContext(request.Prompt.UiLanguage, request.Prompt.BudgetMaxEgp);
        var usage = AiUsage.None;
        var rounds = 0;
        var toolCalls = 0;

        using var turnTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        turnTimeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, limits.TurnTimeoutSeconds)));

        try
        {
            while (true)
            {
                var allowTools = rounds < Math.Max(0, limits.MaxToolRounds);
                var response = await _client.CompleteAsync(
                    new AiChatRequest(
                        request.Provider,
                        request.Model,
                        allowTools ? system : system + FinalRoundNote,
                        messages.ToArray(),
                        ChatToolbox.Definitions,
                        limits.MaxOutputTokens,
                        allowTools),
                    turnTimeout.Token);

                rounds++;
                usage += response.Usage;

                var answered = response.ToolCalls.Count == 0 || !allowTools;
                if (answered || BudgetSpent(request, usage))
                {
                    return Finish(request, context, response.Text, usage, rounds, toolCalls);
                }

                messages.Add(AiMessage.Assistant(response.Text, response.ToolCalls));

                // Every call must be answered (a provider refuses a conversation with an unanswered call), but only the
                // first few are run.
                var perRound = Math.Max(1, limits.MaxToolCallsPerRound);
                for (var index = 0; index < response.ToolCalls.Count; index++)
                {
                    var call = response.ToolCalls[index];
                    var outcome = index < perRound
                        ? await _toolbox.ExecuteAsync(call, context, turnTimeout.Token)
                        : new ChatToolOutcome("""{"error":"too_many_tool_calls_in_one_round"}""", IsError: true);

                    toolCalls += index < perRound ? 1 : 0;
                    messages.Add(AiMessage.ToolResult(call, outcome.ResultJson));
                }
            }
        }
        catch (AiProviderException exception)
        {
            return new ChatTurnOutcome(null, [], usage, rounds, toolCalls, exception.Failure);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The turn's own time limit, not the caller going away.
            return new ChatTurnOutcome(null, [], usage, rounds, toolCalls, AiFailure.Timeout);
        }
    }

    private static ChatTurnOutcome Finish(
        ChatTurnRequest request, ChatToolContext context, string? text, AiUsage usage, int rounds, int toolCalls)
    {
        var productIds = context.Shown.Select(product => product.Id).ToList();
        var reply = ChatText.CleanReply(text, MaxReplyCharacters);
        if (reply.Length == 0)
        {
            reply = productIds.Count > 0 ? request.FallbackReplyWithProducts : request.FallbackReply;
        }

        return new ChatTurnOutcome(reply, productIds, usage, rounds, toolCalls, Failure: null);
    }

    /// <summary>Has this turn alone used what the rest of the day's ceilings allow?</summary>
    private static bool BudgetSpent(ChatTurnRequest request, AiUsage usage)
    {
        if (request.RemainingTokens is { } tokens && usage.Total >= tokens)
        {
            return true;
        }

        return request.RemainingSpendUsd is { } spend
            && request.Pricing is { } pricing
            && pricing.CostUsd(usage) >= spend;
    }
}
