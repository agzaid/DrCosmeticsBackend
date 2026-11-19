using System.ComponentModel.DataAnnotations;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Orders;

namespace LumaBeauty.Api.Areas.Admin.Models.Orders;

/// <param name="Status">One of <c>all</c>, <c>Pending</c>, <c>Confirmed</c>, <c>Shipped</c>, <c>OutForDelivery</c>, <c>Delivered</c>, <c>Cancelled</c>.</param>
/// <param name="Counts">Orders per status plus <c>all</c>; the whole store, not narrowed by the search.</param>
public sealed record OrderIndexModel(
    IReadOnlyList<OrderDto> Rows,
    string Status,
    string? Search,
    int Page,
    int PageSize,
    int Total,
    IReadOnlyDictionary<string, int> Counts);

public sealed class StatusChangeForm
{
    public string? Status { get; set; }

    [StringLength(500, ErrorMessage = "A note is at most 500 characters.")]
    public string? Note { get; set; }
}

public sealed class CollectPaymentForm
{
    [Required(ErrorMessage = "Enter the amount collected.")]
    public decimal? Amount { get; set; }
}

public sealed record OrderDetailsModel(AdminOrderViewDto View, CollectPaymentForm Collect)
{
    public OrderDto Order => View.Order;
}

/// <summary>How an order's state is shown: one label and colour per status, shared by the list, details and slip.</summary>
public static class OrderPills
{
    public static string StatusClass(string status) => status switch
    {
        "Pending" => "badge-soft-warning",
        "Confirmed" => "badge-soft-info",
        "Shipped" => "badge-soft-primary",
        "OutForDelivery" => "badge-soft-primary",
        "Delivered" => "badge-soft-success",
        "Cancelled" => "badge-soft-danger",
        _ => "badge-soft-secondary"
    };

    public static string PaymentLabel(string paymentStatus) => paymentStatus == "Collected" ? "Collected" : "Unpaid";

    public static string PaymentClass(string paymentStatus) =>
        paymentStatus == "Collected" ? "badge-soft-success" : "badge-soft-secondary";

    /// <summary>What the button that moves an order to <paramref name="status"/> says.</summary>
    public static string ActionLabel(string status) => status switch
    {
        "Confirmed" => "Confirm order",
        "Shipped" => "Mark as shipped",
        "OutForDelivery" => "Mark as out for delivery",
        "Delivered" => "Mark as delivered",
        "Cancelled" => "Cancel order",
        _ => status
    };

    public static int Units(OrderDto order) => order.Items.Sum(item => item.Quantity);
}
