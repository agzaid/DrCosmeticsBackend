using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.UseCases.Orders.Queries.GetOrder;

public sealed record GetOrderQuery(
    string OrderId, string? CustomerId, string? GuestSessionId) : IRequest<Result<OrderDto>>;

public sealed class GetOrderQueryHandler
    : IRequestHandler<GetOrderQuery, Result<OrderDto>>
{
    private readonly IOrderReadQueries _queries;

    public GetOrderQueryHandler(IOrderReadQueries queries)
    {
        _queries = queries;
    }

    public async Task<Result<OrderDto>> Handle(
        GetOrderQuery query,
        CancellationToken cancellationToken)
    {
        var orderId = query.OrderId;
        var customerId = query.CustomerId;
        var guestSessionId = query.GuestSessionId;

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
