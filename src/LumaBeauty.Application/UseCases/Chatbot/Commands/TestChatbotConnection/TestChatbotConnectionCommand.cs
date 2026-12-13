using System.Diagnostics;
using LumaBeauty.Application.Chatbot;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Chatbot.Common;

namespace LumaBeauty.Application.UseCases.Chatbot.Commands.TestChatbotConnection;

public sealed record TestChatbotConnectionCommand : IRequest<Result<ChatbotConnectionTestDto>>;

/// <summary>
/// "Send a test message": one tiny, tool-free request to the saved provider and model, so an administrator learns that the
/// key, the address and the model name work before a customer does. The answer says what happened in words that name the
/// failure and the status code and never the provider's own error text. The few tokens it uses are counted like any other.
/// </summary>
public sealed class TestChatbotConnectionCommandHandler
    : IRequestHandler<TestChatbotConnectionCommand, Result<ChatbotConnectionTestDto>>
{
    private readonly IChatbotSettingsRepository _settings;
    private readonly IChatbotRuntime _runtime;
    private readonly IAiChatClient _client;
    private readonly IChatUsageStore _usage;
    private readonly IClock _clock;

    public TestChatbotConnectionCommandHandler(
        IChatbotSettingsRepository settings,
        IChatbotRuntime runtime,
        IAiChatClient client,
        IChatUsageStore usage,
        IClock clock)
    {
        _settings = settings;
        _runtime = runtime;
        _client = client;
        _usage = usage;
        _clock = clock;
    }

    public async Task<Result<ChatbotConnectionTestDto>> Handle(
        TestChatbotConnectionCommand command, CancellationToken cancellationToken)
    {
        var saved = await _settings.GetAsync(cancellationToken);
        var selection = _runtime.Evaluate(saved?.Provider, saved?.Model);
        if (!selection.Ready)
        {
            return Done(false, 0, ChatbotProblems.Explain(selection).Message);
        }

        var clock = Stopwatch.StartNew();
        try
        {
            var response = await _client.CompleteAsync(
                new AiChatRequest(
                    selection.ProviderKey,
                    selection.Model,
                    "This is a connection test. Reply with the single word OK.",
                    [AiMessage.User("ping")],
                    [],
                    MaxOutputTokens: 16,
                    AllowToolCalls: false),
                cancellationToken);

            await _usage.AddAsync(
                _clock.UtcNow, response.Usage, selection.Pricing?.CostUsd(response.Usage) ?? 0m, failed: false, cancellationToken);

            return Done(
                true,
                (int)clock.ElapsedMilliseconds,
                $"\"{selection.ProviderKey}\" answered with model \"{selection.Model}\" in {clock.ElapsedMilliseconds} ms.");
        }
        catch (AiProviderException exception)
        {
            await _usage.AddAsync(_clock.UtcNow, AiUsage.None, 0m, failed: true, cancellationToken);
            return Done(false, (int)clock.ElapsedMilliseconds, Describe(exception));
        }
    }

    private static string Describe(AiProviderException exception)
    {
        var status = exception.HttpStatus is { } code ? $" (HTTP {code})" : string.Empty;
        return exception.Failure switch
        {
            AiFailure.NotConfigured => "The provider is not configured correctly on the server.",
            AiFailure.Authentication => $"The provider refused the API key{status}.",
            AiFailure.RateLimited => $"The provider is rate limiting this key, or the account is out of quota{status}.",
            AiFailure.Timeout => "The provider did not answer in time.",
            AiFailure.Unavailable => $"The provider could not be reached or reported an error{status}.",
            AiFailure.BadResponse => $"The provider's answer was not in the expected format{status}. Check the provider kind and address.",
            AiFailure.Refused => "The provider declined the test request.",
            _ => "The provider could not answer."
        };
    }

    private static Result<ChatbotConnectionTestDto> Done(bool success, int latencyMs, string message) =>
        Result<ChatbotConnectionTestDto>.Ok(new ChatbotConnectionTestDto(success, latencyMs, message));
}
