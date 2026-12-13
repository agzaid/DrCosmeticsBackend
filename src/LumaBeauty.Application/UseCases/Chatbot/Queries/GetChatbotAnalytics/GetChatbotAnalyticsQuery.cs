using LumaBeauty.Application.Chatbot;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Chatbot.Queries.GetChatbotAnalytics;

/// <param name="Days">How far back to look, counted from now.</param>
public sealed record GetChatbotAnalyticsQuery(int Days) : IRequest<Result<ChatbotAnalyticsDto>>;

/// <summary>
/// The assistant's figures for a window: how many visitors started it and used it, what they said their skin type, concern
/// and budget were, which products it recommended and how often they were tapped or bagged, and what the model cost.
/// Aggregates only; the rows behind them hold no name, address or text.
/// </summary>
public sealed class GetChatbotAnalyticsQueryHandler : IRequestHandler<GetChatbotAnalyticsQuery, Result<ChatbotAnalyticsDto>>
{
    private readonly IChatAnalyticsReadQueries _reads;
    private readonly IClock _clock;

    public GetChatbotAnalyticsQueryHandler(IChatAnalyticsReadQueries reads, IClock clock)
    {
        _reads = reads;
        _clock = clock;
    }

    public async Task<Result<ChatbotAnalyticsDto>> Handle(GetChatbotAnalyticsQuery query, CancellationToken cancellationToken)
    {
        var to = _clock.UtcNow;
        var from = to.AddDays(-Math.Clamp(query.Days, 1, 366));
        return Result<ChatbotAnalyticsDto>.Ok(await _reads.GetAsync(from, to, cancellationToken));
    }
}
