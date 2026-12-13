using LumaBeauty.Application.Chatbot;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Chatbot.Queries.GetChatbotSettings;

public sealed record GetChatbotSettingsQuery : IRequest<Result<ChatbotSettingsPageDto>>;

/// <summary>
/// The administrator's page: the switch and the choice that were saved, whether that choice can be used, which providers the
/// deployment offers (never their keys), the limits in force and what the assistant has used today.
/// </summary>
public sealed class GetChatbotSettingsQueryHandler
    : IRequestHandler<GetChatbotSettingsQuery, Result<ChatbotSettingsPageDto>>
{
    private readonly IChatbotSettingsRepository _settings;
    private readonly IChatbotRuntime _runtime;
    private readonly IChatUsageStore _usage;
    private readonly IClock _clock;

    public GetChatbotSettingsQueryHandler(
        IChatbotSettingsRepository settings, IChatbotRuntime runtime, IChatUsageStore usage, IClock clock)
    {
        _settings = settings;
        _runtime = runtime;
        _usage = usage;
        _clock = clock;
    }

    public async Task<Result<ChatbotSettingsPageDto>> Handle(
        GetChatbotSettingsQuery query, CancellationToken cancellationToken)
    {
        var saved = await _settings.GetAsync(cancellationToken);
        var selection = _runtime.Evaluate(saved?.Provider, saved?.Model);
        var today = await _usage.GetDayAsync(_clock.UtcNow, cancellationToken);
        var limits = _runtime.Limits;

        return Result<ChatbotSettingsPageDto>.Ok(new ChatbotSettingsPageDto(
            new ChatbotSettingsDto(
                saved?.Enabled ?? false,
                saved?.Provider ?? string.Empty,
                saved?.Model ?? string.Empty,
                selection.ProviderKey,
                selection.Model,
                selection.Problem,
                saved?.UpdatedAtUtc,
                saved?.UpdatedBy),
            _runtime.DescribeProviders(),
            new ChatbotLimitsDto(
                limits.MaxMessageLength,
                limits.MaxConversationMessages,
                limits.MaxMessagesPerDay,
                limits.MinSecondsBetweenMessages,
                limits.MaxTokensPerSessionPerDay,
                limits.DailyTokenLimit,
                limits.DailySpendLimitUsd,
                limits.MaxOutputTokens,
                limits.SessionDays,
                limits.RetentionDays),
            new ChatbotUsageDto(
                today.Requests, today.FailedRequests, today.InputTokens, today.OutputTokens, today.EstimatedCostUsd)));
    }
}
