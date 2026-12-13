using LumaBeauty.Api.Areas.Admin.Infrastructure;
using LumaBeauty.Api.Areas.Admin.Models.Chatbot;
using LumaBeauty.Application.Chatbot;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Chatbot.Queries.GetChatbotAnalytics;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.Api.Areas.Admin.Controllers;

/// <summary>
/// What the assistant did: how many visitors started it and talked to it, what they said about their skin, concern and
/// budget, which products it recommended and how often they were opened or added to the bag, and what the model cost.
/// <para>
/// The figures are aggregates of anonymous rows: no name, address, cookie or message is stored behind them, so there is
/// nothing here that could identify a visitor even if someone wanted it to.
/// </para>
/// </summary>
[AdminNav("Analytics", "graph-up-arrow", 310, Group = "Shopping assistant")]
public sealed class ChatbotAnalyticsController : AdminControllerBase
{
    private readonly IMediator _mediator;

    public ChatbotAnalyticsController(IMediator mediator) => _mediator = mediator;

    [HttpGet]
    public async Task<IActionResult> Index(int? days, CancellationToken cancellationToken)
    {
        var window = ChatbotAnalyticsPageModel.WindowOf(days);
        var result = await _mediator.Send(new GetChatbotAnalyticsQuery(window), cancellationToken);
        if (!result.IsSuccess)
        {
            ModelState.AddAppError(result.Error!);
        }

        return View(new ChatbotAnalyticsPageModel(result.Value ?? NothingHappened(), window));
    }

    /// <summary>A window with nothing in it, so a failed read still renders the page rather than an error.</summary>
    private static ChatbotAnalyticsDto NothingHappened() => new(
        FromUtc: DateTime.UtcNow,
        ToUtc: DateTime.UtcNow,
        Sessions: 0,
        SessionsWithMessages: 0,
        Messages: 0,
        Recommendations: 0,
        DistinctProductsRecommended: 0,
        ProductClicks: 0,
        AddToCartEvents: 0,
        SkinTypes: [],
        Concerns: [],
        BudgetBands: [],
        TopProducts: [],
        Usage: new ChatbotUsageDto(0, 0, 0, 0, 0m));
}
