using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Orders.Common;
using LumaBeauty.Domain.Orders;

namespace LumaBeauty.Application.UseCases.Orders.Commands.CancelOrder;

public sealed record CancelOrderCommand(string OrderId, string CustomerId) : IRequest<Result<OrderDto>>;

public sealed class CancelOrderCommandHandler
    : IRequestHandler<CancelOrderCommand, Result<OrderDto>>
{
    private readonly ITransactionRunner _runner;
    private readonly IOrderReadQueries _orders;

    public CancelOrderCommandHandler(ITransactionRunner runner, IOrderReadQueries orders)
    {
        _runner = runner;
        _orders = orders;
    }

    public async Task<Result<OrderDto>> Handle(
        CancelOrderCommand command,
        CancellationToken cancellationToken)
    {
        var orderId = command.OrderId;
        var customerId = command.CustomerId;

        var order = await _orders.GetForViewerAsync(orderId, customerId, null, cancellationToken);
        if (order is null)
        {
            return Result<OrderDto>.Fail(AppError.Of(ErrorCodes.NotFound, "The requested resource was not found."));
        }

        if (order.PaymentStatus == nameof(PaymentStatus.Collected))
        {
            return Result<OrderDto>.Fail(AppError.Of(
                ErrorCodes.PaymentCollectedCannotCancel,
                "Payment has already been collected for this order."));
        }

        if (order.Status is not (nameof(FulfillmentStatus.Pending) or nameof(FulfillmentStatus.Confirmed)))
        {
            return Result<OrderDto>.Fail(new AppError(
                ErrorCodes.InvalidOrderTransition,
                $"An order in '{order.Status}' cannot be cancelled.",
                Context: new Dictionary<string, object?>
                {
                    ["from"] = order.Status,
                    ["to"] = nameof(FulfillmentStatus.Cancelled)
                }));
        }

        var outcome = await _runner.ExecuteAsync(
            (attempt, token) => OrderCancellation.CancelAsync(
                attempt, order, customerId, "Cancelled by customer", token),
            cancellationToken);

        if (!outcome.IsSuccess)
        {
            return Result<OrderDto>.Fail(outcome.Error!);
        }

        var updated = await _orders.GetForViewerAsync(orderId, customerId, null, cancellationToken);
        return updated is null
            ? Result<OrderDto>.Fail(AppError.Of(ErrorCodes.InternalError, "The order could not be reloaded."))
            : Result<OrderDto>.Ok(updated);
    }
}
