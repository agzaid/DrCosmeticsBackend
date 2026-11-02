using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Inventory;
using LumaBeauty.Domain.Orders;

namespace LumaBeauty.Application.Orders;

/// <summary>
/// Cancellation restores stock exactly once. The guarded order update happens first, inside the same
/// transaction as the restock and the audit trail; a concurrent cancel loses the guard and rolls back.
/// Coupon usage is deliberately not restored (lifetime usage, D-COUPON).
/// </summary>
internal static class OrderCancellation
{
    public static async Task<Result<Unit>> CancelAsync(
        TransactionAttempt attempt,
        OrderDto order,
        string actorId,
        string note,
        CancellationToken cancellationToken)
    {
        var now = attempt.Clock.UtcNow;

        var guarded = await attempt.Orders.TryMarkCancelledAsync(order.Id, now, cancellationToken);
        if (guarded == 0)
        {
            return Result<Unit>.Fail(new AppError(
                ErrorCodes.InvalidOrderTransition,
                $"An order in '{order.Status}' cannot be cancelled.",
                Context: new Dictionary<string, object?>
                {
                    ["from"] = order.Status,
                    ["to"] = nameof(FulfillmentStatus.Cancelled)
                }));
        }

        foreach (var item in order.Items)
        {
            var adjust = await attempt.Products.TryAdjustStockAsync(
                item.ProductId, item.VariantId, item.Quantity, null, null, now, cancellationToken);

            if (adjust.Status != StockAdjustStatus.Applied || adjust.Result is null)
            {
                return Result<Unit>.Fail(AppError.Of(
                    ErrorCodes.InternalError,
                    $"Stock for variant '{item.VariantId}' could not be restored; the cancellation was rolled back."));
            }

            var result = adjust.Result;
            await attempt.Inventory.AddAdjustmentAsync(new InventoryAdjustment
            {
                ProductId = item.ProductId,
                VariantId = item.VariantId,
                Delta = result.NewStock - result.PreviousStock,
                PreviousStock = result.PreviousStock,
                NewStock = result.NewStock,
                Reason = "Order cancelled",
                ActorId = actorId,
                OrderId = order.Id,
                OccurredAtUtc = now
            }, cancellationToken);
        }

        await attempt.Orders.AddStatusHistoryAsync(new OrderStatusHistory
        {
            OrderId = order.Id,
            Status = FulfillmentStatus.Cancelled,
            ChangedAtUtc = now,
            Note = note
        }, cancellationToken);

        await attempt.UnitOfWork.SaveChangesAsync(cancellationToken);
        return Result<Unit>.Ok(Unit.Value);
    }
}

public sealed class CancelOrderCommandHandler
{
    private readonly ITransactionRunner _runner;
    private readonly IOrderReadQueries _orders;

    public CancelOrderCommandHandler(ITransactionRunner runner, IOrderReadQueries orders)
    {
        _runner = runner;
        _orders = orders;
    }

    public async Task<Result<OrderDto>> HandleAsync(
        string orderId, string customerId, CancellationToken cancellationToken = default)
    {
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

public sealed class ChangeOrderStatusCommandHandler
{
    private readonly ITransactionRunner _runner;
    private readonly IAdminOrderReadQueries _adminOrders;

    public ChangeOrderStatusCommandHandler(ITransactionRunner runner, IAdminOrderReadQueries adminOrders)
    {
        _runner = runner;
        _adminOrders = adminOrders;
    }

    public async Task<Result<OrderDto>> HandleAsync(
        string orderId,
        string? status,
        string? note,
        string actorId,
        CancellationToken cancellationToken = default)
    {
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

public sealed class CollectPaymentCommandHandler
{
    private readonly ITransactionRunner _runner;
    private readonly IAdminOrderReadQueries _adminOrders;

    public CollectPaymentCommandHandler(ITransactionRunner runner, IAdminOrderReadQueries adminOrders)
    {
        _runner = runner;
        _adminOrders = adminOrders;
    }

    public async Task<Result<OrderDto>> HandleAsync(
        string orderId,
        decimal? amount,
        string? note,
        string actorId,
        CancellationToken cancellationToken = default)
    {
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

        if (order.Status is not (nameof(FulfillmentStatus.Shipped) or nameof(FulfillmentStatus.Delivered)))
        {
            return Result<OrderDto>.Fail(new AppError(
                ErrorCodes.PaymentNotEligible,
                "Cash is collected only after the order is shipped or delivered.",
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

public sealed class GetAdminOrdersQueryHandler
{
    private readonly IAdminOrderReadQueries _queries;

    public GetAdminOrdersQueryHandler(IAdminOrderReadQueries queries) => _queries = queries;

    public async Task<Result<PagedOrdersDto>> HandleAsync(
        AdminOrderSearchRequest request, CancellationToken cancellationToken = default)
    {
        if (request.Page < 1 || request.PageSize is < 1 or > 100)
        {
            return Result<PagedOrdersDto>.Fail(
                AppError.Of(ErrorCodes.InvalidPaging, "page must be >= 1 and pageSize between 1 and 100."));
        }

        if (!string.IsNullOrWhiteSpace(request.Status)
            && request.Status != "all"
            && !Enum.TryParse<FulfillmentStatus>(request.Status, true, out _))
        {
            return Result<PagedOrdersDto>.Fail(
                AppError.Of(ErrorCodes.InvalidSort, $"Unknown order status '{request.Status}'."));
        }

        var page = await _queries.SearchAsync(request, cancellationToken);
        return Result<PagedOrdersDto>.Ok(page);
    }
}

public sealed class GetAdminMetricsQueryHandler
{
    private readonly IAdminMetricsQueries _queries;

    public GetAdminMetricsQueryHandler(IAdminMetricsQueries queries) => _queries = queries;

    public Task<AdminMetricsDto> HandleAsync(CancellationToken cancellationToken = default) =>
        _queries.GetAsync(cancellationToken);
}
