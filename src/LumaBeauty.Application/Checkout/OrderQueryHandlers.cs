using LumaBeauty.Application.Common;

namespace LumaBeauty.Application.Checkout;

public sealed class GetOrderQueryHandler
{
    private readonly IOrderReadQueries _queries;

    public GetOrderQueryHandler(IOrderReadQueries queries) => _queries = queries;

    public async Task<Result<OrderDto>> HandleAsync(
        string orderId,
        string? customerId,
        string? guestSessionId,
        CancellationToken cancellationToken = default)
    {
        // A visitor with no login and no guest cookie owns nothing. Answer exactly like a stranger asking for
        // someone else's order (404, D-GUEST-3/A-21) so existence is never revealed. The guard also keeps a
        // null viewer from matching legacy orders whose owner columns are NULL.
        if (string.IsNullOrEmpty(customerId) && string.IsNullOrEmpty(guestSessionId))
        {
            return Result<OrderDto>.Fail(
                AppError.Of(ErrorCodes.NotFound, "The requested resource was not found."));
        }

        var order = await _queries.GetForViewerAsync(orderId, customerId, guestSessionId, cancellationToken);
        return order is null
            ? Result<OrderDto>.Fail(AppError.Of(ErrorCodes.NotFound, "The requested resource was not found."))
            : Result<OrderDto>.Ok(order);
    }
}

public sealed class GetCheckoutAttemptQueryHandler
{
    private readonly IIdempotencyStore _idempotency;
    private readonly IOrderReadQueries _orders;

    public GetCheckoutAttemptQueryHandler(IIdempotencyStore idempotency, IOrderReadQueries orders)
    {
        _idempotency = idempotency;
        _orders = orders;
    }

    public async Task<Result<PlaceOrderResponse>> HandleAsync(
        string idempotencyKey,
        string? customerId,
        string? guestSessionId,
        CancellationToken cancellationToken = default)
    {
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

public sealed class GetCustomerOrdersQueryHandler
{
    private readonly IOrderReadQueries _queries;

    public GetCustomerOrdersQueryHandler(IOrderReadQueries queries) => _queries = queries;

    public async Task<Result<PagedOrdersDto>> HandleAsync(
        string customerId, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        if (page < 1 || pageSize is < 1 or > 100)
        {
            return Result<PagedOrdersDto>.Fail(
                AppError.Of(ErrorCodes.InvalidPaging, "page must be >= 1 and pageSize between 1 and 100."));
        }

        var orders = await _queries.GetCustomerOrdersAsync(customerId, page, pageSize, cancellationToken);
        return Result<PagedOrdersDto>.Ok(orders);
    }
}
