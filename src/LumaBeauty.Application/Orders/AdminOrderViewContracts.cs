using LumaBeauty.Application.Common;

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
/// <param name="CanCollectPayment">Cash may be collected now (the order has shipped, is out for delivery, or is delivered, and is still unpaid).</param>
public sealed record AdminOrderViewDto(
    OrderDto Order,
    IReadOnlyList<string> NextStatuses,
    bool CanCollectPayment,
    string? PaymentCollectedBy,
    IReadOnlyDictionary<string, int> CurrentStock);
