using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Orders.Common;
using LumaBeauty.Domain.Orders;

namespace LumaBeauty.Application.UseCases.Orders.Commands.ChangeOrderStatus;

public sealed record ChangeOrderStatusCommand(
    string OrderId, string? Status, string? Note, string ActorId) : IRequest<Result<OrderDto>>;

public sealed class ChangeOrderStatusCommandHandler
    : IRequestHandler<ChangeOrderStatusCommand, Result<OrderDto>>
{
    private readonly ITransactionRunner _runner;
    private readonly IAdminOrderReadQueries _adminOrders;

    public ChangeOrderStatusCommandHandler(ITransactionRunner runner, IAdminOrderReadQueries adminOrders)
    {
        _runner = runner;
        _adminOrders = adminOrders;
    }

    public async Task<Result<OrderDto>> Handle(
        ChangeOrderStatusCommand command,
        CancellationToken cancellationToken)
    {
        var orderId = command.OrderId;
        var status = command.Status;
        var note = command.Note;
        var actorId = command.ActorId;

        if (string.IsNullOrWhiteSpace(status) || !Enum.TryParse<FulfillmentStatus>(status, true, out var target))
        {
            return Result<OrderDto>.Fail(AppError.Validation(
                new Dictionary<string, string[]> { ["status"] = new[] { "Unknown fulfilment status." } },
                "Unknown fulfilment status."));
        }

        var order = await _adminOrders.GetByIdAsync(orderId, cancellationToken);
        if (order is null)
        {
            return Result<OrderDto>.Fail(AppError.Of(ErrorCodes.NotFound, "The requested resource was not found."));
        }

        if (!Enum.TryParse<FulfillmentStatus>(order.Status, true, out var current))
        {
            return Result<OrderDto>.Fail(AppError.Of(
                ErrorCodes.InternalError, "The stored order status is invalid."));
        }

        if (current == target)
        {
            return Result<OrderDto>.Ok(order);
        }

        if (!FulfillmentTransitions.CanTransition(current, target))
        {
            return Result<OrderDto>.Fail(new AppError(
                ErrorCodes.InvalidOrderTransition,
                $"An order in '{current}' cannot move to '{target}'.",
                Context: new Dictionary<string, object?>
                {
                    ["from"] = current.ToString(),
                    ["to"] = target.ToString()
                }));
        }

        if (target == FulfillmentStatus.Cancelled && order.PaymentStatus == nameof(PaymentStatus.Collected))
        {
            return Result<OrderDto>.Fail(AppError.Of(
                ErrorCodes.PaymentCollectedCannotCancel,
                "Payment has already been collected for this order."));
        }

        var outcome = await _runner.ExecuteAsync(async (attempt, token) =>
        {
            if (target == FulfillmentStatus.Cancelled)
            {
                return await OrderCancellation.CancelAsync(
                    attempt, order, actorId, note ?? "Cancelled by administrator", token);
            }

            var now = attempt.Clock.UtcNow;
            var affected = await attempt.Orders.TryTransitionStatusAsync(
                order.Id, current, target, now, token);

            if (affected == 0)
            {
                return Result<Unit>.Fail(new AppError(
                    ErrorCodes.InvalidOrderTransition,
                    "The order status changed while this request was processed.",
                    Context: new Dictionary<string, object?>
                    {
                        ["from"] = current.ToString(),
                        ["to"] = target.ToString()
                    }));
            }

            await attempt.Orders.AddStatusHistoryAsync(new OrderStatusHistory
            {
                OrderId = order.Id,
                Status = target,
                ChangedAtUtc = now,
                Note = note ?? $"Order status updated to {target}"
            }, token);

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
