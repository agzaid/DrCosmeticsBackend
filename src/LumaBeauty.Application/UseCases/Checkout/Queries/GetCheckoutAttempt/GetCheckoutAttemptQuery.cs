using LumaBeauty.Application.Checkout;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Checkout.Common;

namespace LumaBeauty.Application.UseCases.Checkout.Queries.GetCheckoutAttempt;

public sealed record GetCheckoutAttemptQuery(
    string IdempotencyKey, string? CustomerId, string? GuestSessionId) : IRequest<Result<PlaceOrderResponse>>;

public sealed class GetCheckoutAttemptQueryHandler
    : IRequestHandler<GetCheckoutAttemptQuery, Result<PlaceOrderResponse>>
{
    private readonly IIdempotencyStore _idempotency;
    private readonly IOrderReadQueries _orders;

    public GetCheckoutAttemptQueryHandler(IIdempotencyStore idempotency, IOrderReadQueries orders)
    {
        _idempotency = idempotency;
        _orders = orders;
    }

    public async Task<Result<PlaceOrderResponse>> Handle(
        GetCheckoutAttemptQuery query,
        CancellationToken cancellationToken)
    {
        var idempotencyKey = query.IdempotencyKey;
        var customerId = query.CustomerId;
        var guestSessionId = query.GuestSessionId;

        var scope = CheckoutScope.Build(customerId, guestSessionId);
        if (scope is null)
        {
            return Result<PlaceOrderResponse>.Fail(
                AppError.Of(ErrorCodes.NotFound, "The requested resource was not found."));
        }

        var orderId = await _idempotency.FindOrderIdAsync(scope, idempotencyKey, cancellationToken);
        if (orderId is null)
        {
            return Result<PlaceOrderResponse>.Fail(
                AppError.Of(ErrorCodes.NotFound, "The requested resource was not found."));
        }

        var order = await _orders.GetForViewerAsync(orderId, customerId, guestSessionId, cancellationToken);
        if (order is null)
        {
            return Result<PlaceOrderResponse>.Fail(
                AppError.Of(ErrorCodes.NotFound, "The requested resource was not found."));
        }

        return Result<PlaceOrderResponse>.Ok(new PlaceOrderResponse(order, true, null));
    }
}
