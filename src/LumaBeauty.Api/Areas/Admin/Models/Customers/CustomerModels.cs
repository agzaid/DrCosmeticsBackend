using LumaBeauty.Application.Administration;

namespace LumaBeauty.Api.Areas.Admin.Models.Customers;

/// <summary>How a customer's access is drawn: the pill's label and colour.</summary>
public static class CustomerAccessDisplay
{
    public static string Label(CustomerAccess access) => access switch
    {
        CustomerAccess.Blocked => "Blocked",
        CustomerAccess.LockedTemporarily => "Locked out",
        _ => "Active"
    };

    public static string BadgeClass(CustomerAccess access) => access switch
    {
        CustomerAccess.Blocked => "badge-soft-danger",
        CustomerAccess.LockedTemporarily => "badge-soft-warning",
        _ => "badge-soft-success"
    };

    public static string StatusBadgeClass(string status) => status switch
    {
        "Pending" => "badge-soft-warning",
        "Confirmed" => "badge-soft-info",
        "Shipped" => "badge-soft-primary",
        "OutForDelivery" => "badge-soft-primary",
        "Delivered" => "badge-soft-success",
        "Cancelled" => "badge-soft-danger",
        _ => "badge-soft-secondary"
    };
}

public sealed record CustomerIndexModel(PagedCustomersDto Page, string? Search, string State);
