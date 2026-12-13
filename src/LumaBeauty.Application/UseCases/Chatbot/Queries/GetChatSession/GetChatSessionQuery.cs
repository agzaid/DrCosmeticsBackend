using LumaBeauty.Application.Chatbot;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Chatbot.Common;

namespace LumaBeauty.Application.UseCases.Chatbot.Queries.GetChatSession;

/// <param name="SessionSecret">The value of the visitor's cookie, if they sent one.</param>
public sealed record GetChatSessionQuery(string? SessionSecret) : IRequest<Result<ChatSessionDto>>;

/// <summary>
/// The visitor's own session, so the storefront can skip the questions it already asked. No cookie, an unknown one, an
/// expired one and a session that agreed to an older privacy notice all answer the same: not active.
/// </summary>
public sealed class GetChatSessionQueryHandler : IRequestHandler<GetChatSessionQuery, Result<ChatSessionDto>>
{
    private readonly IChatSessionRepository _sessions;
    private readonly IClock _clock;

    public GetChatSessionQueryHandler(IChatSessionRepository sessions, IClock clock)
    {
        _sessions = sessions;
        _clock = clock;
    }

    public async Task<Result<ChatSessionDto>> Handle(GetChatSessionQuery query, CancellationToken cancellationToken)
    {
        var session = await _sessions.FindAsync(query.SessionSecret, _clock.UtcNow, cancellationToken);

        return Result<ChatSessionDto>.Ok(
            session is null || !string.Equals(session.NoticeVersion, ChatbotNotice.CurrentVersion, StringComparison.Ordinal)
                ? ChatSessionDto.Inactive
                : ChatSessionMapping.ToDto(session));
    }
}
