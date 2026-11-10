using LumaBeauty.Application.Common;

namespace LumaBeauty.Application.Administration;

/// <summary>How an account stands with the lockout machinery of Identity.</summary>
public enum CustomerAccess
{
    Active,

    /// <summary>Blocked by an administrator: locked out until further notice.</summary>
    Blocked,

    /// <summary>Locked for a limited time by the sign-in protection (too many wrong passwords); it lifts by itself.</summary>
    LockedTemporarily
}

public static class CustomerAccessRules
{
    /// <summary>
    /// A block is a lockout that ends in the year 9999. Anything that ends sooner is the automatic, short lockout
    /// that Identity applies after repeated wrong passwords.
    /// </summary>
    public static readonly DateTimeOffset IndefiniteLockout = DateTimeOffset.MaxValue;

    /// <summary>Lockouts ending after this moment count as administrator blocks.</summary>
    public static readonly DateTimeOffset BlockThreshold = new(9000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static CustomerAccess Classify(DateTimeOffset? lockoutEnd, DateTimeOffset now) =>
        lockoutEnd is not { } end || end <= now ? CustomerAccess.Active
        : end >= BlockThreshold ? CustomerAccess.Blocked
        : CustomerAccess.LockedTemporarily;
}

/// <summary>The state filter of the customer list.</summary>
public static class CustomerStateFilter
{
    public const string All = "all";
    public const string Active = "active";
    public const string Blocked = "blocked";

    public static string Normalize(string? value) =>
        string.Equals(value, Active, StringComparison.OrdinalIgnoreCase) ? Active
        : string.Equals(value, Blocked, StringComparison.OrdinalIgnoreCase) ? Blocked
        : All;
}

/// <param name="State">One of <see cref="CustomerStateFilter"/>: <c>blocked</c> means "cannot sign in right now" (blocked or locked out).</param>
public sealed record CustomerSearchRequest(string? Search, string? State, int Page, int PageSize);

/// <summary>
/// One customer of the list with the figures worked out by the database. Orders counts every order the customer
/// placed; TotalSpent leaves out the cancelled ones.
/// </summary>
public sealed record CustomerListItemDto(
    string Id,
    string FullName,
    string Email,
    string? MobileNumber,
    int OrderCount,
    decimal TotalSpent,
    DateTime? LastOrderAtUtc,
    CustomerAccess Access,
    DateTime? LockedUntilUtc);

public sealed record PagedCustomersDto(IReadOnlyList<CustomerListItemDto> Items, int Page, int PageSize, int Total);

public sealed record CustomerAddressDto(
    string Id,
    string? Label,
    string FullName,
    string MobileNumber,
    string Governorate,
    string City,
    string StreetAddress,
    string? BuildingApt,
    string? DeliveryNotes,
    bool IsDefault);

public sealed record CustomerOrderDto(string Id, string OrderNumber, DateTime CreatedAtUtc, string Status, decimal Total);

/// <param name="OrderCount">Every order placed by the customer.</param>
/// <param name="CancelledOrderCount">How many of them were cancelled.</param>
/// <param name="TotalSpent">The totals of the orders that were not cancelled.</param>
/// <param name="AverageOrder">TotalSpent over the number of orders that were not cancelled; 0 without any.</param>
public sealed record CustomerDetailsDto(
    string Id,
    string FullName,
    string Email,
    string? MobileNumber,
    CustomerAccess Access,
    DateTime? LockedUntilUtc,
    int OrderCount,
    int CancelledOrderCount,
    decimal TotalSpent,
    decimal AverageOrder,
    DateTime? LastOrderAtUtc,
    int WishlistCount,
    IReadOnlyList<CustomerAddressDto> Addresses,
    IReadOnlyList<CustomerOrderDto> RecentOrders);

/// <summary>Whom a block or unblock was applied to (for the confirmation message).</summary>
public sealed record CustomerIdentityDto(string Id, string FullName, string Email);

/// <summary>Reads for the customer pages. Only accounts in the customer role (and not in the admin role) are visible.</summary>
public interface ICustomerAdminReadQueries
{
    Task<PagedCustomersDto> SearchAsync(CustomerSearchRequest request, CancellationToken cancellationToken = default);

    /// <summary>Null when the id is not a customer account (unknown, or an administrator).</summary>
    Task<CustomerDetailsDto?> GetDetailsAsync(
        string customerId, int recentOrders, CancellationToken cancellationToken = default);
}

/// <summary>The account changes an administrator may make to a customer. Administrators are never touched.</summary>
public interface ICustomerAccountAdmin
{
    /// <summary>
    /// Locks the account out until further notice and invalidates every session it has. NotFound when the id is not a
    /// customer account.
    /// </summary>
    Task<Result<CustomerIdentityDto>> BlockAsync(string customerId, CancellationToken cancellationToken = default);

    /// <summary>Lifts a block or a temporary lockout and forgets the failed attempts. NotFound when not a customer account.</summary>
    Task<Result<CustomerIdentityDto>> UnblockAsync(string customerId, CancellationToken cancellationToken = default);
}
