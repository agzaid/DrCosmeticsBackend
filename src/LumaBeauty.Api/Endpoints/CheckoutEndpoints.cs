using LumaBeauty.Api.Common;
using LumaBeauty.Application.Checkout;
using LumaBeauty.Application.Common;
using LumaBeauty.Infrastructure;
using LumaBeauty.Application.Orders;

namespace LumaBeauty.Api.Endpoints;

public static class CheckoutEndpoints
{
    public static void MapCheckoutEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").WithTags("Checkout");

        group.MapPost("/checkout/quote", async (
            QuoteCheckoutRequest request,
            HttpContext context,
            QuoteCheckoutQueryHandler handler,
            CancellationToken cancellationToken) =>
        {
            var result = await handler.HandleAsync(request, cancellationToken);
            return result.IsSuccess
                ? Results.Ok(result.Value)
                : ApiResults.Problem(context, result.Error!);
        }).WithName("QuoteCheckout");

        group.MapPost("/orders", async (
            PlaceOrderRequest request,
            HttpContext context,
            ViewerResolver viewers,
            PlaceOrderCommandHandler handler,
            IGuestSessionStore guestSessions,
            GuestSessionOptions guestOptions,
            IWebHostEnvironment environment,
            ILogger<PlaceOrderCommandHandler> logger,
            CancellationToken cancellationToken) =>
        {
            var idempotencyKey = context.Request.Headers["X-Idempotency-Key"].ToString();
            if (string.IsNullOrWhiteSpace(idempotencyKey))
            {
                return ApiResults.Problem(
                    context,
                    AppError.Of(
                        ErrorCodes.IdempotencyKeyRequired,
                        "The X-Idempotency-Key header is required."));
            }

            var viewer = await viewers.ResolveAsync(cancellationToken);
            var result = await handler.HandleAsync(
                request, viewer.CustomerId, viewer.GuestSessionId, idempotencyKey, cancellationToken);

            if (!result.IsSuccess)
            {
                return ApiResults.Problem(context, result.Error!);
            }

            var response = result.Value!;

            // A guest can read the order for the full retention period counted from placement, not from when
            // the browser first created its session (D-GUEST-4). The browser cookie is re-issued with the
            // extended expiry; the credential value itself does not change.
            if (!response.IsDuplicate
                && viewer.CustomerId is null
                && viewer.GuestSessionId is not null
                && context.Request.Cookies.TryGetValue(GuestCookie.Name, out var guestSecret))
            {
                try
                {
                    var expiresAt = await guestSessions.RenewAsync(
                        viewer.GuestSessionId, guestOptions.Lifetime, cancellationToken);

                    if (expiresAt is { } expiry)
                    {
                        context.Response.Cookies.Append(
                            GuestCookie.Name,
                            guestSecret,
                            GuestCookie.Options(
                                !environment.IsDevelopment(),
                                new DateTimeOffset(DateTime.SpecifyKind(expiry, DateTimeKind.Utc))));
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    // The order is committed; failing to extend guest access must not turn it into an error.
                    logger.LogWarning(exception, "Guest session renewal failed after order placement.");
                }
            }

            return Results.Json(
                response,
                statusCode: response.IsDuplicate
                    ? StatusCodes.Status200OK
                    : StatusCodes.Status201Created);
        }).RequireRateLimiting("checkout").WithName("PlaceOrder");

        group.MapGet("/orders/{id}", async (
            string id,
            HttpContext context,
            ViewerResolver viewers,
            GetOrderQueryHandler handler,
            CancellationToken cancellationToken) =>
        {
            var viewer = await viewers.ResolveAsync(cancellationToken);
            var result = await handler.HandleAsync(
                id, viewer.CustomerId, viewer.GuestSessionId, cancellationToken);

            return result.IsSuccess
                ? Results.Ok(new { order = result.Value })
                : ApiResults.Problem(context, result.Error!);
        }).WithName("GetOrder");

        group.MapPost("/orders/{id}/cancel", async (
            string id,
            HttpContext context,
            ICurrentUser currentUser,
            CancelOrderCommandHandler handler,
            CancellationToken cancellationToken) =>
        {
            if (!currentUser.IsAuthenticated || currentUser.Id is null)
            {
                return ApiResults.Problem(
                    context, AppError.Of(ErrorCodes.NotAuthenticated, "Sign in to cancel an order."));
            }

            var result = await handler.HandleAsync(id, currentUser.Id, cancellationToken);
            return result.IsSuccess
                ? Results.Ok(new { order = result.Value })
                : ApiResults.Problem(context, result.Error!);
        }).RequireAuthorization("Customer").WithName("CancelOrder");

        group.MapGet("/checkout/attempts/{idempotencyKey}", async (
            string idempotencyKey,
            HttpContext context,
            ViewerResolver viewers,
            GetCheckoutAttemptQueryHandler handler,
            CancellationToken cancellationToken) =>
        {
            var viewer = await viewers.ResolveAsync(cancellationToken);
            var result = await handler.HandleAsync(
                idempotencyKey, viewer.CustomerId, viewer.GuestSessionId, cancellationToken);

            return result.IsSuccess
                ? Results.Ok(new { order = result.Value!.Order, isDuplicate = true })
                : ApiResults.Problem(context, result.Error!);
        }).WithName("GetCheckoutAttempt");
    }
}
