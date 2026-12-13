using LumaBeauty.Application.Chatbot;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.Localization;
using LumaBeauty.Application.UseCases.Chatbot.Common;
using LumaBeauty.Domain.Chat;
using Microsoft.Extensions.Localization;

namespace LumaBeauty.Application.UseCases.Chatbot.Commands.RecordChatEvent;

public sealed record RecordChatEventCommand(string? SessionSecret, ChatEventRequest Request) : IRequest<Result>;

/// <summary>
/// A visitor tapped, or bagged, a product the assistant had shown them. Only that: an id the assistant never showed to this
/// session is not an event, and is quietly ignored rather than refused, so the answer does not tell a caller which ids
/// were. The count per visitor is capped, so the table cannot be grown by repeating the call.
/// </summary>
public sealed class RecordChatEventCommandHandler : IRequestHandler<RecordChatEventCommand, Result>
{
    private readonly IChatSessionRepository _sessions;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;
    private readonly IStringLocalizer<ApplicationMessages> _text;

    public RecordChatEventCommandHandler(
        IChatSessionRepository sessions,
        IUnitOfWork unitOfWork,
        IClock clock,
        IStringLocalizer<ApplicationMessages> text)
    {
        _sessions = sessions;
        _unitOfWork = unitOfWork;
        _clock = clock;
        _text = text;
    }

    public async Task<Result> Handle(RecordChatEventCommand command, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        var session = await _sessions.FindAsync(command.SessionSecret, now, cancellationToken);
        if (session is null)
        {
            return Result.Fail(ChatErrors.Of(ErrorCodes.ChatSessionRequired, _text[ChatMessages.SessionRequired].Value));
        }

        // The validator has checked both; parse again to get the typed value.
        var request = command.Request;
        if (!ChatCodes.TryParseEventType(request.Type, out var type) || request.ProductId is null)
        {
            return Result.Ok();
        }

        if (await _sessions.CountEventsAsync(session.Id, cancellationToken) >= ChatLimitRules.MaxEventsPerSession
            || !await _sessions.WasRecommendedAsync(session.Id, request.ProductId, cancellationToken))
        {
            return Result.Ok();
        }

        await _sessions.AddEventAsync(session.Id, type, request.ProductId, now, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Ok();
    }
}
