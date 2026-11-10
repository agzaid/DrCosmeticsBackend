using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;

namespace LumaBeauty.Infrastructure.Repositories;

/// <summary>
/// Blocks and unblocks customer accounts through Identity. A block is a lockout without an end date plus a new
/// security stamp, written in one update: the host validates the stamp of the sign-in cookie on every request, so
/// the customer's sessions on every device stop working at once, and the lockout keeps them from signing in again.
/// </summary>
public sealed class CustomerAccountAdmin : ICustomerAccountAdmin
{
    private readonly UserManager<ApplicationUser> _users;

    public CustomerAccountAdmin(UserManager<ApplicationUser> users) => _users = users;

    public async Task<Result<CustomerIdentityDto>> BlockAsync(
        string customerId, CancellationToken cancellationToken = default)
    {
        var user = await FindCustomerAsync(customerId);
        if (user is null)
        {
            return NotFound();
        }

        user.LockoutEnabled = true;
        user.LockoutEnd = CustomerAccessRules.IndefiniteLockout;
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        return await SaveAsync(user);
    }

    public async Task<Result<CustomerIdentityDto>> UnblockAsync(
        string customerId, CancellationToken cancellationToken = default)
    {
        var user = await FindCustomerAsync(customerId);
        if (user is null)
        {
            return NotFound();
        }

        user.LockoutEnd = null;
        user.AccessFailedCount = 0;
        return await SaveAsync(user);
    }

    /// <summary>The account only when it is a customer and not an administrator.</summary>
    private async Task<ApplicationUser?> FindCustomerAsync(string customerId)
    {
        var user = await _users.FindByIdAsync(customerId);
        if (user is null
            || !await _users.IsInRoleAsync(user, AccountRoles.Customer)
            || await _users.IsInRoleAsync(user, AccountRoles.Admin))
        {
            return null;
        }

        return user;
    }

    private async Task<Result<CustomerIdentityDto>> SaveAsync(ApplicationUser user)
    {
        var updated = await _users.UpdateAsync(user);
        if (!updated.Succeeded)
        {
            return Result<CustomerIdentityDto>.Fail(AppError.Of(
                ErrorCodes.ConcurrencyConflict,
                "The account was changed by someone else just now. Reload the page and try again."));
        }

        return Result<CustomerIdentityDto>.Ok(new CustomerIdentityDto(user.Id, user.FullName, user.Email ?? string.Empty));
    }

    private static Result<CustomerIdentityDto> NotFound() =>
        Result<CustomerIdentityDto>.Fail(AppError.Of(ErrorCodes.NotFound, "Customer not found"));
}
