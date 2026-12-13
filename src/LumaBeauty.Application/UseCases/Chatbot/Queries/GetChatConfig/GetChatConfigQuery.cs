using LumaBeauty.Application.Chatbot;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Domain.Chat;

namespace LumaBeauty.Application.UseCases.Chatbot.Queries.GetChatConfig;

public sealed record GetChatConfigQuery : IRequest<Result<ChatConfigDto>>;

/// <summary>
/// What the storefront asks once, on load, to decide whether to show the assistant at all. <c>Enabled</c> is true only when
/// an administrator switched it on <em>and</em> the provider and model are usable, so the launcher never promises a chat that
/// could not be answered. Nothing about the provider, its key or its model is in the answer.
/// </summary>
public sealed class GetChatConfigQueryHandler : IRequestHandler<GetChatConfigQuery, Result<ChatConfigDto>>
{
    private readonly IChatbotRuntime _runtime;

    public GetChatConfigQueryHandler(IChatbotRuntime runtime) => _runtime = runtime;

    public async Task<Result<ChatConfigDto>> Handle(GetChatConfigQuery query, CancellationToken cancellationToken)
    {
        var state = await _runtime.GetStateAsync(cancellationToken);
        var limits = _runtime.Limits;

        return Result<ChatConfigDto>.Ok(new ChatConfigDto(
            state.Available,
            ChatbotNotice.CurrentVersion,
            limits.MaxMessageLength,
            limits.MaxConversationMessages,
            limits.RetentionDays,
            limits.SessionDays,
            ChatBudgetRanges.MinAmountEgp,
            ChatBudgetRanges.MaxAmountEgp,
            ChatBudgetRanges.All
                .Select(range => new ChatBudgetRangeDto(range.Band.ToCode(), range.MinEgp, range.MaxEgp))
                .ToList()));
    }
}
