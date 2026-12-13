using LumaBeauty.Application.Chatbot;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.Localization;
using LumaBeauty.Application.UseCases.Chatbot.Common;
using LumaBeauty.Domain.Chat;
using Microsoft.Extensions.Localization;

namespace LumaBeauty.Application.UseCases.Chatbot.Commands.StartChatSession;

/// <param name="Request">What the visitor answered, and that they agreed to the privacy notice (checked by the validator).</param>
/// <param name="ExistingSecret">The visitor's cookie, when they have one: its session is updated instead of a second one made.</param>
public sealed record StartChatSessionCommand(StartChatSessionRequest Request, string? ExistingSecret)
    : IRequest<Result<StartChatSessionResult>>;

/// <summary>
/// Starts an anonymous session, or updates the answers of the one the visitor already has. Nothing is asked of the visitor
/// but the three optional answers and their agreement to the privacy notice; what is stored is those answers as canonical
/// codes, when they agreed and to which version of the notice. The secret that opens the session is generated here, handed
/// back once for the cookie, and only its hash is kept.
/// </summary>
public sealed class StartChatSessionCommandHandler
    : IRequestHandler<StartChatSessionCommand, Result<StartChatSessionResult>>
{
    private readonly IChatbotRuntime _runtime;
    private readonly IChatSessionRepository _sessions;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;
    private readonly IStringLocalizer<ApplicationMessages> _text;

    public StartChatSessionCommandHandler(
        IChatbotRuntime runtime,
        IChatSessionRepository sessions,
        IUnitOfWork unitOfWork,
        IClock clock,
        IStringLocalizer<ApplicationMessages> text)
    {
        _runtime = runtime;
        _sessions = sessions;
        _unitOfWork = unitOfWork;
        _clock = clock;
        _text = text;
    }

    public async Task<Result<StartChatSessionResult>> Handle(
        StartChatSessionCommand command, CancellationToken cancellationToken)
    {
        var state = await _runtime.GetStateAsync(cancellationToken);
        if (!state.Available)
        {
            return Result<StartChatSessionResult>.Fail(
                ChatErrors.Of(ErrorCodes.ChatDisabled, _text[ChatMessages.Disabled].Value));
        }

        var request = command.Request;
        var now = _clock.UtcNow;

        var session = await _sessions.FindAsync(command.ExistingSecret, now, cancellationToken);
        var created = session is null;
        string? newSecret = null;

        if (session is null)
        {
            newSecret = ChatSessionSecret.Generate();
            session = new ChatSession
            {
                Id = Guid.NewGuid(),
                SecretHash = ChatSessionSecret.Hash(newSecret),
                CreatedAtUtc = now,
                ExpiresAtUtc = now.AddDays(Math.Max(1, _runtime.Limits.SessionDays))
            };
            await _sessions.AddAsync(session, cancellationToken);
        }

        session.ConsentedAtUtc = now;
        session.NoticeVersion = ChatbotNotice.CurrentVersion;
        session.Language = request.Language!;
        ApplyAnswers(session, request);

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result<StartChatSessionResult>.Ok(new StartChatSessionResult(
            ChatSessionMapping.ToDto(session), created, newSecret, session.ExpiresAtUtc));
    }

    /// <summary>Every answer replaces the one before; a skipped question clears it. The validator has already vouched for the codes.</summary>
    private static void ApplyAnswers(ChatSession session, StartChatSessionRequest request)
    {
        session.SkinType = ChatCodes.TryParseSkinType(request.SkinType, out var skin) ? skin : null;
        session.Concern = ChatCodes.TryParseConcern(request.Concern, out var concern) ? concern : null;

        session.BudgetBand = null;
        session.BudgetMaxEgp = null;

        if (request.Budget?.AmountEgp is { } amount)
        {
            session.BudgetMaxEgp = Math.Round(amount, 2, MidpointRounding.AwayFromZero);
            session.BudgetBand = ChatBudgetRanges.BandFor(session.BudgetMaxEgp.Value);
        }
        else if (ChatCodes.TryParseBudgetBand(request.Budget?.Range, out var band))
        {
            session.BudgetBand = band;
            session.BudgetMaxEgp = ChatBudgetRanges.For(band).MaxEgp;
        }
    }
}
