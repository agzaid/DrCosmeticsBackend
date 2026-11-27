using LumaBeauty.Api.Common;
using LumaBeauty.Application.Checkout;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.Orders;
using LumaBeauty.Application.UseCases.Checkout.Commands.PlaceOrder;
using LumaBeauty.Application.UseCases.Checkout.Queries.GetCheckoutAttempt;
using LumaBeauty.Application.UseCases.Checkout.Queries.QuoteCheckout;
using LumaBeauty.Application.UseCases.Orders.Commands.CancelOrder;
using LumaBeauty.Application.UseCases.Orders.Commands.IssueInvoice;
using LumaBeauty.Application.UseCases.Orders.Queries.GetOrder;
using LumaBeauty.Infrastructure;
using LumaBeauty.Infrastructure.Checkout;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace LumaBeauty.Api.Controllers;

/// <summary>
/// Placing an order and reading it back. The idempotency key and the guest session cookie are HTTP concerns and
/// stay here; the order itself is the use case's business.
/// </summary>
[Route("api/v1")]
[Tags("Checkout")]
public sealed class CheckoutController : ApiControllerBase
{
    private readonly IMediator _mediator;
    private readonly ViewerResolver _viewers;
    private readonly ICurrentUser _currentUser;
    private readonly IGuestSessionStore _guestSessions;
    private readonly GuestSessionOptions _guestOptions;
    private readonly IWebHostEnvironment _environment;
    private readonly ILogger<CheckoutController> _logger;

    public CheckoutController(
        IMediator mediator,
        ViewerResolver viewers,
        ICurrentUser currentUser,
        IGuestSessionStore guestSessions,
        GuestSessionOptions guestOptions,
        IWebHostEnvironment environment,
        ILogger<CheckoutController> logger)
    {
        _mediator = mediator;
        _viewers = viewers;
        _currentUser = currentUser;
        _guestSessions = guestSessions;
        _guestOptions = guestOptions;
        _environment = environment;
        _logger = logger;
    }

    [HttpPost("checkout/quote", Name = "QuoteCheckout")]
    public async Task<IActionResult> Quote(
        [FromBody] QuoteCheckoutRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new QuoteCheckoutQuery(request), cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : ProblemFrom(result.Error!);
    }

    [HttpPost("orders", Name = "PlaceOrder")]
    [EnableRateLimiting("checkout")]
    public async Task<IActionResult> PlaceOrder(
        [FromBody] PlaceOrderRequest request,
        CancellationToken cancellationToken)
    {
        var idempotencyKey = Request.Headers["X-Idempotency-Key"].ToString();
        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            return ProblemFrom(ApiErrors.IdempotencyKeyRequired(HttpContext));
        }

        var viewer = await _viewers.ResolveAsync(cancellationToken);
        var result = await _mediator.Send(
            new PlaceOrderCommand(request, viewer.CustomerId, viewer.GuestSessionId, idempotencyKey),
            cancellationToken);

        if (!result.IsSuccess)
        {
            return ProblemFrom(result.Error!);
        }

        var response = result.Value!;

        // A guest can read the order for the full retention period counted from placement, not from when
        // the browser first created its session (D-GUEST-4). The browser cookie is re-issued with the
        // extended expiry; the credential value itself does not change.
        if (!response.IsDuplicate
            && viewer.CustomerId is null
            && viewer.GuestSessionId is not null
            && Request.Cookies.TryGetValue(GuestCookie.Name, out var guestSecret))
        {
            try
            {
                var expiresAt = await _guestSessions.RenewAsync(
                    viewer.GuestSessionId, _guestOptions.Lifetime, cancellationToken);

                if (expiresAt is { } expiry)
                {
                    Response.Cookies.Append(
                        GuestCookie.Name,
                        guestSecret,
                        GuestCookie.Options(
                            !_environment.IsDevelopment(),
                            new DateTimeOffset(DateTime.SpecifyKind(expiry, DateTimeKind.Utc))));
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // The order is committed; failing to extend guest access must not turn it into an error.
                _logger.LogWarning(exception, "Guest session renewal failed after order placement.");
            }
        }

        return StatusCode(
            response.IsDuplicate ? StatusCodes.Status200OK : StatusCodes.Status201Created,
            response);
    }

    [HttpGet("orders/{id}", Name = "GetOrder")]
    public async Task<IActionResult> GetOrder([FromRoute] string id, CancellationToken cancellationToken)
    {
        var viewer = await _viewers.ResolveAsync(cancellationToken);
        var result = await _mediator.Send(
            new GetOrderQuery(id, viewer.CustomerId, viewer.GuestSessionId), cancellationToken);

        return result.IsSuccess
            ? Ok(new { order = result.Value })
            : ProblemFrom(result.Error!);
    }

    [HttpPost("orders/{id}/invoice", Name = "IssueOrderInvoice")]
    public async Task<IActionResult> IssueInvoice([FromRoute] string id, CancellationToken cancellationToken)
    {
        var viewer = await _viewers.ResolveAsync(cancellationToken);
        var result = await _mediator.Send(
            new IssueInvoiceCommand(id, false, viewer.CustomerId, viewer.GuestSessionId), cancellationToken);

        return result.IsSuccess
            ? Ok(new { order = result.Value })
            : ProblemFrom(result.Error!);
    }

    [HttpPost("orders/{id}/cancel", Name = "CancelOrder")]
    [Authorize(Policy = "Customer")]
    public async Task<IActionResult> CancelOrder([FromRoute] string id, CancellationToken cancellationToken)
    {
        if (!_currentUser.IsAuthenticated || _currentUser.Id is null)
        {
            return ProblemFrom(ApiErrors.SignInToCancel(HttpContext));
        }

        var result = await _mediator.Send(new CancelOrderCommand(id, _currentUser.Id), cancellationToken);
        return result.IsSuccess
            ? Ok(new { order = result.Value })
            : ProblemFrom(result.Error!);
    }

    [HttpGet("checkout/attempts/{idempotencyKey}", Name = "GetCheckoutAttempt")]
    public async Task<IActionResult> GetCheckoutAttempt(
        [FromRoute] string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var viewer = await _viewers.ResolveAsync(cancellationToken);
        var result = await _mediator.Send(
            new GetCheckoutAttemptQuery(idempotencyKey, viewer.CustomerId, viewer.GuestSessionId),
            cancellationToken);

        return result.IsSuccess
            ? Ok(new { order = result.Value!.Order, isDuplicate = true })
            : ProblemFrom(result.Error!);
    }
}
