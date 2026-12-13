using LumaBeauty.Application.Chatbot;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Chatbot.Commands.DeleteChatSession;

public sealed record DeleteChatSessionCommand(string? SessionSecret) : IRequest<Result>;

/// <summary>
/// "Delete my data": the visitor's session and everything recorded under it (the answers, the products shown, the clicks)
/// go in one statement. A visitor with nothing to delete gets the same answer as one who had, so it cannot be used to
/// learn whether a cookie was valid.
/// </summary>
public sealed class DeleteChatSessionCommandHandler : IRequestHandler<DeleteChatSessionCommand, Result>
{
    private readonly IChatSessionRepository _sessions;

    public DeleteChatSessionCommandHandler(IChatSessionRepository sessions) => _sessions = sessions;

    public async Task<Result> Handle(DeleteChatSessionCommand command, CancellationToken cancellationToken)
    {
        await _sessions.DeleteAsync(command.SessionSecret, cancellationToken);
        return Result.Ok();
    }
}
