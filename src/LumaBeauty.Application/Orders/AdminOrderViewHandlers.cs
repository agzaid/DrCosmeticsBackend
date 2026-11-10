using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Orders;

namespace LumaBeauty.Application.Orders;

/// <summary>What an order page needs beyond <see cref="OrderDto"/>: who collected the cash and today's stock per variant.</summary>
/// <param name="PaymentCollectedBy">The administrator who recorded the cash collection (name, else e-mail, else id), or null.</param>
/// <param name="CurrentStock">The stock level now, by variant id; a variant that no longer exists is absent.</param>
public sealed record AdminOrderExtrasDto(string? PaymentCollectedBy, IReadOnlyDictionary<string, int> CurrentStock);

public interface IAdminOrderExtrasQueries
{
    Task<AdminOrderExtrasDto> GetAsync(string orderId, CancellationToken cancellationToken = default);
}

/// <summary>
/// An order as an administrator sees it, with the actions that are possible right now. The page offers exactly these
/// and nothing else; the command handlers still enforce the same rules for a request that was not built from the page.
/// </summary>
/// <param name="NextStatuses">The statuses the order may move to now, in lifecycle order.</param>
/// <param name="CanCollectPayment">Cash may be collected now (the order is shipped or delivered and still unpaid).</param>
public sealed record AdminOrderViewDto(
    OrderDto Order,
    IReadOnlyList<string> NextStatuses,
    bool CanCollectPayment,
    string? PaymentCollectedBy,
    IReadOnlyDictionary<string, int> CurrentStock);

public sealed class GetAdminOrderQueryHandler
{
    private readonly IAdminOrderReadQueries _orders;
    private readonly IAdminOrderExtrasQueries _extras;

    public GetAdminOrderQueryHandler(IAdminOrderReadQueries orders, IAdminOrderExtrasQueries extras)
    {
        _orders = orders;
        _extras = extras;
    }

    public async Task<Result<AdminOrderViewDto>> HandleAsync(
        string orderId, CancellationToken cancellationToken = default)
    {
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
            && order.Status is nameof(FulfillmentStatus.Shipped) or nameof(FulfillmentStatus.Delivered);

        var extras = await _extras.GetAsync(order.Id, cancellationToken);
        return Result<AdminOrderViewDto>.Ok(new AdminOrderViewDto(
            order, next, canCollect, extras.PaymentCollectedBy, extras.CurrentStock));
    }
}
