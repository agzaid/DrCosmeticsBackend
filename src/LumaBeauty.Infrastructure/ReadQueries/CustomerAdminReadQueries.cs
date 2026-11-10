using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Orders;
using LumaBeauty.Infrastructure.Identity;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.ReadQueries;

public sealed class CustomerAdminReadQueries : ICustomerAdminReadQueries
{
    private readonly ApplicationDbContext _db;
    private readonly IClock _clock;

    public CustomerAdminReadQueries(ApplicationDbContext db, IClock clock)
    {
        _db = db;
        _clock = clock;
    }

    /// <summary>Accounts in the customer role that are not also administrators.</summary>
    internal static IQueryable<ApplicationUser> CustomerAccounts(ApplicationDbContext db) =>
        db.Users
            .AsNoTracking()
            .Where(user =>
                db.UserRoles.Any(link => link.UserId == user.Id
                    && db.Roles.Any(role => role.Id == link.RoleId && role.Name == AccountRoles.Customer))
                && !db.UserRoles.Any(link => link.UserId == user.Id
                    && db.Roles.Any(role => role.Id == link.RoleId && role.Name == AccountRoles.Admin)));

    public async Task<PagedCustomersDto> SearchAsync(
        CustomerSearchRequest request, CancellationToken cancellationToken = default)
    {
        var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        var customers = CustomerAccounts(_db);

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var term = request.Search.Trim();
            customers = customers.Where(user =>
                user.FullName.Contains(term)
                || (user.Email != null && user.Email.Contains(term))
                || (user.MobileNumber != null && user.MobileNumber.Contains(term)));
        }

        switch (CustomerStateFilter.Normalize(request.State))
        {
            case CustomerStateFilter.Active:
                customers = customers.Where(user => user.LockoutEnd == null || user.LockoutEnd <= now);
                break;
            case CustomerStateFilter.Blocked:
                customers = customers.Where(user => user.LockoutEnd > now);
                break;
        }

        var total = await customers.CountAsync(cancellationToken);
        var page = Paging.ClampPage(request.Page);

        var users = await customers
            .OrderBy(user => user.FullName)
            .ThenBy(user => user.Email)
            .ThenBy(user => user.Id)
            .Skip((page - 1) * request.PageSize)
            .Take(request.PageSize)
            .Select(user => new
            {
                user.Id,
                user.FullName,
                user.Email,
                user.MobileNumber,
                user.LockoutEnd
            })
            .ToListAsync(cancellationToken);

        // One grouped query for the whole page (not one per customer): the database does the arithmetic.
        var ids = users.Select(user => user.Id).ToList();
        var stats = ids.Count == 0
            ? new Dictionary<string, OrderStats>()
            : await _db.Orders
                .AsNoTracking()
                .Where(order => order.CustomerId != null && ids.Contains(order.CustomerId))
                .GroupBy(order => order.CustomerId!)
                .Select(group => new OrderStats(
                    group.Key,
                    group.Count(),
                    group.Count(order => order.Status == FulfillmentStatus.Cancelled),
                    group.Sum(order => order.Status == FulfillmentStatus.Cancelled ? 0m : order.Total),
                    group.Max(order => order.CreatedAtUtc)))
                .ToDictionaryAsync(row => row.CustomerId, cancellationToken);

        var items = users.Select(user =>
        {
            stats.TryGetValue(user.Id, out var figures);
            var access = CustomerAccessRules.Classify(user.LockoutEnd, now);
            return new CustomerListItemDto(
                user.Id,
                user.FullName,
                user.Email ?? string.Empty,
                user.MobileNumber,
                figures?.OrderCount ?? 0,
                figures?.Spent ?? 0m,
                figures is null ? null : AsUtc(figures.LastOrderAtUtc),
                access,
                access == CustomerAccess.LockedTemporarily ? user.LockoutEnd!.Value.UtcDateTime : null);
        }).ToList();

        return new PagedCustomersDto(items, page, request.PageSize, total);
    }

    public async Task<CustomerDetailsDto?> GetDetailsAsync(
        string customerId, int recentOrders, CancellationToken cancellationToken = default)
    {
        var user = await CustomerAccounts(_db)
            .Where(account => account.Id == customerId)
            .Select(account => new { account.Id, account.FullName, account.Email, account.MobileNumber, account.LockoutEnd })
            .FirstOrDefaultAsync(cancellationToken);
        if (user is null)
        {
            return null;
        }

        var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);

        var figures = await _db.Orders
            .AsNoTracking()
            .Where(order => order.CustomerId == customerId)
            .GroupBy(order => order.CustomerId!)
            .Select(group => new OrderStats(
                group.Key,
                group.Count(),
                group.Count(order => order.Status == FulfillmentStatus.Cancelled),
                group.Sum(order => order.Status == FulfillmentStatus.Cancelled ? 0m : order.Total),
                group.Max(order => order.CreatedAtUtc)))
            .FirstOrDefaultAsync(cancellationToken);

        var recent = await _db.Orders
            .AsNoTracking()
            .Where(order => order.CustomerId == customerId)
            .OrderByDescending(order => order.CreatedAtUtc)
            .ThenByDescending(order => order.Id)
            .Take(recentOrders)
            .Select(order => new { order.Id, order.OrderNumber, order.CreatedAtUtc, order.Status, order.Total })
            .ToListAsync(cancellationToken);

        var addresses = await _db.CustomerAddresses
            .AsNoTracking()
            .Where(address => address.UserId == customerId)
            .OrderByDescending(address => address.IsDefault)
            .ThenBy(address => address.CreatedAtUtc)
            .ThenBy(address => address.Id)
            .Select(address => new CustomerAddressDto(
                address.Id,
                address.Label,
                address.FullName,
                address.MobileNumber,
                address.Governorate,
                address.City,
                address.StreetAddress,
                address.BuildingApt,
                address.DeliveryNotes,
                address.IsDefault))
            .ToListAsync(cancellationToken);

        var wishlistCount = await _db.WishlistItems.CountAsync(item => item.UserId == customerId, cancellationToken);

        var orderCount = figures?.OrderCount ?? 0;
        var cancelled = figures?.CancelledCount ?? 0;
        var spent = figures?.Spent ?? 0m;
        var counted = orderCount - cancelled;
        var access = CustomerAccessRules.Classify(user.LockoutEnd, now);

        return new CustomerDetailsDto(
            user.Id,
            user.FullName,
            user.Email ?? string.Empty,
            user.MobileNumber,
            access,
            access == CustomerAccess.LockedTemporarily ? user.LockoutEnd!.Value.UtcDateTime : null,
            orderCount,
            cancelled,
            spent,
            counted == 0 ? 0m : Math.Round(spent / counted, 2, MidpointRounding.AwayFromZero),
            figures is null ? null : AsUtc(figures.LastOrderAtUtc),
            wishlistCount,
            addresses,
            recent.Select(order => new CustomerOrderDto(
                    order.Id, order.OrderNumber, AsUtc(order.CreatedAtUtc), order.Status.ToString(), order.Total))
                .ToList());
    }

    private static DateTime AsUtc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private sealed record OrderStats(
        string CustomerId, int OrderCount, int CancelledCount, decimal Spent, DateTime LastOrderAtUtc);
}
