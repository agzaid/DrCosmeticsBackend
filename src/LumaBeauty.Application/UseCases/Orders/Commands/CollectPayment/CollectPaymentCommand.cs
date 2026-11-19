using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Domain.Orders;

namespace LumaBeauty.Application.UseCases.Orders.Commands.CollectPayment;

public sealed record CollectPaymentCommand(
    string OrderId, decimal? Amount, string? Note, string ActorId) : IRequest<Result<OrderDto>>;

public sealed class CollectPaymentCommandHandler
    : IRequestHandler<CollectPaymentCommand, Result<OrderDto>>
{
    private readonly ITransactionRunner _runner;
    private readonly IAdminOrderReadQueries _adminOrders;

    public CollectPaymentCommandHandler(ITransactionRunner runner, IAdminOrderReadQueries adminOrders)
    {
        _runner = runner;
        _adminOrders = adminOrders;
    }

    public async Task<Result<OrderDto>> Handle(
        CollectPaymentCommand command,
        CancellationToken cancellationToken)
    {
        var orderId = command.OrderId;
        var amount = command.Amount;
        var note = command.Note;
        var actorId = command.ActorId;

        var order = await _adminOrders.GetByIdAsync(orderId, cancellationToken);
        if (order is null)
        {
            return Result<OrderDto>.Fail(AppError.Of(ErrorCodes.NotFound, "The requested resource was not found."));
        }

        var effective = amount ?? order.Total;

        if (order.PaymentStatus == nameof(PaymentStatus.Collected))
        {
            var recorded = order.PaymentCollectedAmount ?? order.Total;
            return Math.Abs(recorded - effective) < 0.01m
                ? Result<OrderDto>.Ok(order)
                : Result<OrderDto>.Fail(new AppError(
                    ErrorCodes.PaymentConflict,
                    "Payment was already collected with a different amount.",
                    Context: new Dictionary<string, object?>
                    {
                        ["collectedAmount"] = recorded,
                        ["requestedAmount"] = effective
                    }));
        }

        if (Math.Abs(effective - order.Total) >= 0.01m)
        {
            return Result<OrderDto>.Fail(new AppError(
                ErrorCodes.PaymentConflict,
                "The collected amount must equal the order total for cash on delivery.",
                Context: new Dictionary<string, object?>
                {
                    ["orderTotal"] = order.Total,
                    ["requestedAmount"] = effective
                }));
        }

        if (order.Status is not (nameof(FulfillmentStatus.Shipped)
            or nameof(FulfillmentStatus.OutForDelivery)
            or nameof(FulfillmentStatus.Delivered)))
        {
            return Result<OrderDto>.Fail(new AppError(
                ErrorCodes.PaymentNotEligible,
                "Cash is collected only after the order is shipped or out for delivery.",
                Context: new Dictionary<string, object?> { ["status"] = order.Status }));
        }

        var outcome = await _runner.ExecuteAsync(async (attempt, token) =>
        {
            var affected = await attempt.Orders.TryCollectPaymentAsync(
                order.Id, effective, actorId, attempt.Clock.UtcNow, token);

            if (affected == 0)
            {
                return Result<Unit>.Fail(AppError.Of(
                    ErrorCodes.PaymentConflict,
                    "The payment state changed while this request was processed."));
            }

            await attempt.UnitOfWork.SaveChangesAsync(token);
            return Result<Unit>.Ok(Unit.Value);
        }, cancellationToken);

        if (!outcome.IsSuccess)
        {
            return Result<OrderDto>.Fail(outcome.Error!);
        }

        var updated = await _adminOrders.GetByIdAsync(orderId, cancellationToken);
        return updated is null
            ? Result<OrderDto>.Fail(AppError.Of(ErrorCodes.InternalError, "The order could not be reloaded."))
            : Result<OrderDto>.Ok(updated);
    }
}
