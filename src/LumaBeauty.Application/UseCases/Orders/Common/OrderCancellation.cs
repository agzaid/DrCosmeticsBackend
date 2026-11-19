using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Inventory;
using LumaBeauty.Domain.Orders;

namespace LumaBeauty.Application.UseCases.Orders.Common;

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
