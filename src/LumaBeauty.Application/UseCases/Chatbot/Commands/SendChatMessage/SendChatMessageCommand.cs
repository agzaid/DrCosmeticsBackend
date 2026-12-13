using System.Globalization;
using LumaBeauty.Application.Chatbot;
using LumaBeauty.Application.Chatbot.Engine;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.Localization;
using LumaBeauty.Application.UseCases.Chatbot.Common;
using LumaBeauty.Domain.Chat;
using Microsoft.Extensions.Localization;

namespace LumaBeauty.Application.UseCases.Chatbot.Commands.SendChatMessage;

/// <param name="SessionSecret">The visitor's cookie.</param>
public sealed record SendChatMessageCommand(string? SessionSecret, ChatMessageRequest Request)
    : IRequest<Result<ChatReplyDto>>;

/// <summary>
/// One customer message, from the door to the reply. In this order, and each step before anything it guards costs money:
/// the assistant is on; the message is a sensible size; the visitor has a session that agreed to the current notice; the
/// day's ceilings for everyone are not used up; the visitor's own allowances (pace, messages, tokens, conversation length)
/// have room, and the place the message takes is saved <em>before</em> the model is asked, so a visitor cannot send
/// requests faster than they are counted; then the turn runs. Whatever the turn used is recorded whether it worked or not.
/// <para>
/// The model has no access to anything here: it receives text and read-only catalogue tools, and the products that reach
/// the customer's screen are the ones the catalogue confirmed in this very turn. Nothing the customer typed, and nothing
/// the model wrote, is stored.
/// </para>
/// </summary>
public sealed class SendChatMessageCommandHandler : IRequestHandler<SendChatMessageCommand, Result<ChatReplyDto>>
{
    private readonly IChatbotRuntime _runtime;
    private readonly IChatSessionRepository _sessions;
    private readonly IChatUsageStore _usage;
    private readonly ChatTurnRunner _runner;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;
    private readonly IStringLocalizer<ApplicationMessages> _text;

    public SendChatMessageCommandHandler(
        IChatbotRuntime runtime,
        IChatSessionRepository sessions,
        IChatUsageStore usage,
        ChatTurnRunner runner,
        IUnitOfWork unitOfWork,
        IClock clock,
        IStringLocalizer<ApplicationMessages> text)
    {
        _runtime = runtime;
        _sessions = sessions;
        _usage = usage;
        _runner = runner;
        _unitOfWork = unitOfWork;
        _clock = clock;
        _text = text;
    }

    public async Task<Result<ChatReplyDto>> Handle(SendChatMessageCommand command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var limits = _runtime.Limits;

        var state = await _runtime.GetStateAsync(cancellationToken);
        if (!state.Enabled)
        {
            return Fail(ErrorCodes.ChatDisabled, ChatMessages.Disabled);
        }

        // ---- What was asked -------------------------------------------------------------------------------------
        var errors = new Dictionary<string, string[]>();
        var raw = request.Message ?? string.Empty;

        // Past a generous multiple of the limit there is no point cleaning the text to learn that it is too long.
        var wayTooLong = raw.Length > limits.MaxMessageLength * 4;
        var message = wayTooLong ? string.Empty : ChatText.CleanUserText(raw, int.MaxValue);

        if (wayTooLong || message.Length > limits.MaxMessageLength)
        {
            errors["message"] = [_text[ChatMessages.MessageTooLong, limits.MaxMessageLength].Value];
        }
        else if (message.Length == 0)
        {
            errors["message"] = [_text[ChatMessages.MessageRequired].Value];
        }

        if (!Guid.TryParse(request.ConversationId, out var conversationId) || conversationId == Guid.Empty)
        {
            errors["conversationId"] = [_text[ChatMessages.InvalidConversation].Value];
        }

        if (request.Language is not (null or "en" or "ar"))
        {
            errors["language"] = [_text[ChatMessages.InvalidLanguage].Value];
        }

        if (errors.Count > 0)
        {
            return Result<ChatReplyDto>.Fail(
                ChatErrors.Validation(errors, _text[ValidationMessages.CorrectTheFields].Value));
        }

        // ---- Who is asking --------------------------------------------------------------------------------------
        var now = _clock.UtcNow;
        var session = await _sessions.FindAsync(command.SessionSecret, now, cancellationToken);
        if (session is null || !string.Equals(session.NoticeVersion, ChatbotNotice.CurrentVersion, StringComparison.Ordinal))
        {
            return Fail(ErrorCodes.ChatSessionRequired, ChatMessages.SessionRequired);
        }

        if (!state.Available)
        {
            return Fail(ErrorCodes.ChatUnavailable, ChatMessages.Unavailable);
        }

        // ---- The day's ceilings, for everyone together ------------------------------------------------------------
        var today = await _usage.GetDayAsync(now, cancellationToken);
        var pricing = state.Selection.Pricing;

        long? remainingTokens = limits.DailyTokenLimit > 0
            ? limits.DailyTokenLimit - (today.InputTokens + today.OutputTokens)
            : null;
        decimal? remainingSpend = limits.DailySpendLimitUsd > 0 && pricing is not null
            ? limits.DailySpendLimitUsd - today.EstimatedCostUsd
            : null;

        if (remainingTokens is <= 0 || remainingSpend is <= 0)
        {
            return Fail(ErrorCodes.ChatBudgetExhausted, ChatMessages.BudgetExhausted);
        }

        // ---- This visitor's allowances ----------------------------------------------------------------------------
        var decision = ChatLimitRules.TryBeginMessage(session, now, conversationId, limits);
        if (!decision.Allowed)
        {
            return decision.Violation switch
            {
                ChatLimitViolation.DailyMessages or ChatLimitViolation.DailyTokens =>
                    Fail(ErrorCodes.ChatDailyLimitReached, ChatMessages.DailyLimit, decision.RetryAfterSeconds),
                ChatLimitViolation.ConversationFull =>
                    Fail(ErrorCodes.ChatConversationLimitReached, ChatMessages.ConversationFull),
                _ => Fail(ErrorCodes.ChatRateLimited, ChatMessages.TooFast, decision.RetryAfterSeconds)
            };
        }

        // The place is taken before the model is asked. Two requests of one visitor cannot both take the last place: the
        // second one's save finds the row changed and is refused as too fast.
        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (ConcurrencyConflictException)
        {
            return Fail(ErrorCodes.ChatRateLimited, ChatMessages.TooFast, retryAfterSeconds: 1);
        }

        // ---- The turn -------------------------------------------------------------------------------------------
        var script = ChatText.DetectScript(message);
        var uiLanguage = request.Language ?? session.Language;
        var fallbackLanguage = script switch
        {
            "arabic" => "ar",
            "latin" => "en",
            _ => uiLanguage
        };

        var outcome = await _runner.RunAsync(
            new ChatTurnRequest(
                state.Selection.ProviderKey,
                state.Selection.Model,
                new ChatPromptContext(
                    uiLanguage,
                    session.SkinType?.ToCode(),
                    session.Concern?.ToCode(),
                    session.BudgetMaxEgp,
                    script),
                ChatHistoryBuilder.Build(request.History, message, limits),
                TextIn(ChatMessages.NoAnswer, fallbackLanguage),
                TextIn(ChatMessages.NoAnswerWithProducts, fallbackLanguage),
                remainingTokens,
                remainingSpend,
                pricing),
            limits,
            cancellationToken);

        // ---- What it cost, whether or not it worked ----------------------------------------------------------------
        var cost = pricing?.CostUsd(outcome.Usage) ?? 0m;
        await _usage.AddAsync(now, outcome.Usage, cost, failed: outcome.Failure is not null, cancellationToken);
        if (outcome.Usage.Total > 0)
        {
            await _sessions.AddUsageAsync(session.Id, outcome.Usage.Total, cancellationToken);
        }

        if (outcome.Failure is not null)
        {
            // Which failure is for the logs (the adapter wrote it there); the customer is told only that it is unavailable.
            return Fail(ErrorCodes.ChatUnavailable, ChatMessages.Unavailable);
        }

        if (outcome.ProductIds.Count > 0)
        {
            await _sessions.AddRecommendationsAsync(session.Id, outcome.ProductIds, now, cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return Result<ChatReplyDto>.Ok(new ChatReplyDto(
            outcome.Reply!,
            outcome.ProductIds,
            ChatLimitRules.MessagesLeftInConversation(session, limits)));
    }

    private Result<ChatReplyDto> Fail(string code, string messageKey, int? retryAfterSeconds = null) =>
        Result<ChatReplyDto>.Fail(ChatErrors.Of(code, _text[messageKey].Value, retryAfterSeconds));

    /// <summary>A catalogue message in a chosen language: the customer's own, which may differ from the storefront's.</summary>
    private string TextIn(string key, string language)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language == "ar" ? "ar" : "en");
            return _text[key].Value;
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
