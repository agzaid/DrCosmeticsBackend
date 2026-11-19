using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.Orders;
using LumaBeauty.Domain.Orders;

namespace LumaBeauty.Application.UseCases.Orders.Queries.GetAdminOrder;

public sealed record GetAdminOrderQuery(string OrderId) : IRequest<Result<AdminOrderViewDto>>;

public sealed class GetAdminOrderQueryHandler
    : IRequestHandler<GetAdminOrderQuery, Result<AdminOrderViewDto>>
{
    private readonly IAdminOrderReadQueries _orders;
    private readonly IAdminOrderExtrasQueries _extras;

    public GetAdminOrderQueryHandler(IAdminOrderReadQueries orders, IAdminOrderExtrasQueries extras)
    {
        _orders = orders;
        _extras = extras;
    }

    public async Task<Result<AdminOrderViewDto>> Handle(
        GetAdminOrderQuery query,
        CancellationToken cancellationToken)
    {
        var orderId = query.OrderId;

        var order = string.IsNullOrWhiteSpace(orderId)
            ? null
            : await _orders.GetByIdAsync(orderId, cancellationToken);

        if (order is null)
        {
            return Result<AdminOrderViewDto>.Fail(
                AppError.Of(ErrorCodes.NotFound, "The requested resource was not found."));
        }

        var collected = order.PaymentStatus == nameof(PaymentStatus.Collected);
        var next = Enum.TryParse<FulfillmentStatus>(order.Status, true, out var current)
            ? Enum.GetValues<FulfillmentStatus>()
                .Where(target => FulfillmentTransitions.CanTransition(current, target))
                // Cash already collected cannot be given back: cancelling is refused for such an order.
                .Where(target => !(collected && target == FulfillmentStatus.Cancelled))
                .Select(target => target.ToString())
                .ToList()
            : new List<string>();

        var canCollect = !collected
            && order.Status is nameof(FulfillmentStatus.Shipped)
                or nameof(FulfillmentStatus.OutForDelivery)
                or nameof(FulfillmentStatus.Delivered);

        var extras = await _extras.GetAsync(order.Id, cancellationToken);
        return Result<AdminOrderViewDto>.Ok(new AdminOrderViewDto(
            order, next, canCollect, extras.PaymentCollectedBy, extras.CurrentStock));
    }
}
