using LumaBeauty.Api.Common;
using LumaBeauty.Application.Chatbot;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Chatbot.Commands.DeleteChatSession;
using LumaBeauty.Application.UseCases.Chatbot.Commands.RecordChatEvent;
using LumaBeauty.Application.UseCases.Chatbot.Commands.SendChatMessage;
using LumaBeauty.Application.UseCases.Chatbot.Commands.StartChatSession;
using LumaBeauty.Application.UseCases.Chatbot.Queries.GetChatConfig;
using LumaBeauty.Application.UseCases.Chatbot.Queries.GetChatSession;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace LumaBeauty.Api.Controllers;

/// <summary>
/// The shopping assistant for visitors. Nobody signs in: a visitor is a random secret in a cookie, issued when they agree to
/// the privacy notice. The controller only translates HTTP into requests (reading the cookie, setting it, choosing the
/// status); every rule, every limit and every call to the AI provider is a use case's. The AI provider's address, key and
/// model never appear in any answer.
/// </summary>
[Route("api/v1/chat")]
[Tags("Shopping assistant")]
public sealed class ChatController : ApiControllerBase
{
    private readonly IMediator _mediator;
    private readonly IWebHostEnvironment _environment;

    public ChatController(IMediator mediator, IWebHostEnvironment environment)
    {
        _mediator = mediator;
        _environment = environment;
    }

    /// <summary>Whether to show the assistant, and what the questions and limits are. Needs no session.</summary>
    [HttpGet("config", Name = "GetChatConfig")]
    public async Task<IActionResult> Config(CancellationToken cancellationToken) =>
        FromResult(await _mediator.Send(new GetChatConfigQuery(), cancellationToken));

    [HttpGet("session", Name = "GetChatSession")]
    public async Task<IActionResult> Session(CancellationToken cancellationToken) =>
        FromResult(await _mediator.Send(new GetChatSessionQuery(Secret()), cancellationToken));

    /// <summary>Starts a session (201, and the cookie), or updates the answers of the one the visitor has (200).</summary>
    [HttpPost("session", Name = "StartChatSession")]
    [EnableRateLimiting("chat-session")]
    public async Task<IActionResult> Start([FromBody] StartChatSessionRequest request, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new StartChatSessionCommand(request, Secret()), cancellationToken);
        if (!result.IsSuccess)
        {
            return ProblemFrom(result.Error!);
        }

        var started = result.Value!;
        if (started.Created)
        {
            Response.Cookies.Append(
                ChatCookie.Name,
                started.NewSecret!,
                ChatCookie.Options(Secure(), new DateTimeOffset(DateTime.SpecifyKind(started.CookieExpiresAtUtc!.Value, DateTimeKind.Utc))));
        }

        return StatusCode(started.Created ? StatusCodes.Status201Created : StatusCodes.Status200OK, started.Session);
    }

    /// <summary>"Delete my data": the session and everything recorded under it, and the cookie.</summary>
    [HttpDelete("session", Name = "DeleteChatSession")]
    [EnableRateLimiting("chat-session")]
    public async Task<IActionResult> DeleteSession(CancellationToken cancellationToken)
    {
        await _mediator.Send(new DeleteChatSessionCommand(Secret()), cancellationToken);
        Response.Cookies.Delete(ChatCookie.Name, ChatCookie.ForDeletion(Secure()));
        return NoContent();
    }

    [HttpPost("messages", Name = "SendChatMessage")]
    [EnableRateLimiting("chat-message")]
    public async Task<IActionResult> Message([FromBody] ChatMessageRequest request, CancellationToken cancellationToken) =>
        FromResult(await _mediator.Send(new SendChatMessageCommand(Secret(), request), cancellationToken));

    /// <summary>A tap, or an addition to the bag, of a product the assistant showed this visitor. Anything else is ignored.</summary>
    [HttpPost("events", Name = "RecordChatEvent")]
    [EnableRateLimiting("chat-event")]
    public async Task<IActionResult> RecordEvent([FromBody] ChatEventRequest request, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new RecordChatEventCommand(Secret(), request), cancellationToken);
        return result.IsSuccess ? NoContent() : ProblemFrom(result.Error!);
    }

    private string? Secret() => Request.Cookies.TryGetValue(ChatCookie.Name, out var secret) ? secret : null;

    private bool Secure() => !_environment.IsDevelopment();
}
