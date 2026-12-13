using LumaBeauty.Api.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Inquiries.Commands.SendProductInquiry;
using LumaBeauty.Application.UseCases.Feedback.Commands.SubmitFeedback;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace LumaBeauty.Api.Controllers;

public sealed record ProductInquiryRequest(string? Name, string? Phone, string? Message);
public sealed record FeedbackRequest(string? Name, string? Contact, int Rating, string? Message);

/// <summary>Requests for products the shop does not list; they reach the owner by email.</summary>
[Route("api/v1")]
[Tags("Inquiries")]
public sealed class InquiriesController : ApiControllerBase
{
    private readonly IMediator _mediator;

    public InquiriesController(IMediator mediator) => _mediator = mediator;

    [HttpPost("inquiries", Name = "SendProductInquiry")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Send(
        [FromBody] ProductInquiryRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new SendProductInquiryCommand(request.Name, request.Phone, request.Message), cancellationToken);

        return result.IsSuccess ? NoContent() : ProblemFrom(result.Error!);
    }

    [HttpPost("feedback", Name = "SubmitFeedback")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Feedback(
        [FromBody] FeedbackRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(
            new SubmitFeedbackCommand(request.Name, request.Contact, request.Rating, request.Message), cancellationToken);

        return result.IsSuccess ? NoContent() : ProblemFrom(result.Error!);
    }
}
