using LumaBeauty.Application.Common;
using Microsoft.AspNetCore.Identity;

namespace LumaBeauty.Infrastructure.Identity;

public sealed class AccountService : IAccountService
{
    public const string AdminRole = "admin";
    public const string CustomerRole = "customer";

    private readonly UserManager<ApplicationUser> _users;
    private readonly RoleManager<IdentityRole> _roles;

    public AccountService(UserManager<ApplicationUser> users, RoleManager<IdentityRole> roles)
    {
        _users = users;
        _roles = roles;
    }

    public async Task<AccountCreateResult> CreateCustomerAsync(
        string email, string password, string fullName, string? mobileNumber,
        CancellationToken cancellationToken = default)
    {
        var existing = await _users.FindByEmailAsync(email);
        if (existing is not null)
        {
            return new AccountCreateResult(false, null, true, Array.Empty<string>());
        }

        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            FullName = fullName,
            MobileNumber = mobileNumber,
            EmailConfirmed = true
        };

        var created = await _users.CreateAsync(user, password);
        if (!created.Succeeded)
        {
            return new AccountCreateResult(
                false, null, false, created.Errors.Select(error => error.Description).ToList());
        }

        await EnsureRoleAsync(CustomerRole);
        await _users.AddToRoleAsync(user, CustomerRole);

        return new AccountCreateResult(true, user.Id, false, Array.Empty<string>());
    }

    public async Task<CredentialCheckResult> CheckCredentialsAsync(
        string email, string password, CancellationToken cancellationToken = default)
    {
        var user = await _users.FindByEmailAsync(email);
        if (user is null)
        {
            return new CredentialCheckResult(false, null, false);
        }

        if (await _users.IsLockedOutAsync(user))
        {
            return new CredentialCheckResult(false, null, true);
        }

        if (!await _users.CheckPasswordAsync(user, password))
        {
            await _users.AccessFailedAsync(user);
            return new CredentialCheckResult(false, null, false);
        }

        await _users.ResetAccessFailedCountAsync(user);
        return new CredentialCheckResult(true, user.Id, false);
    }

    public async Task<AccountProfile?> GetProfileAsync(
        string userId, CancellationToken cancellationToken = default)
    {
        var user = await _users.FindByIdAsync(userId);
        if (user is null)
        {
            return null;
        }

        var roles = await _users.GetRolesAsync(user);
        var role = roles.Contains(AdminRole) ? AdminRole : CustomerRole;

        return new AccountProfile(user.Id, user.Email ?? string.Empty, user.FullName, user.MobileNumber, role);
    }

    public async Task<bool> HasRoleAsync(
        string userId, string role, CancellationToken cancellationToken = default)
    {
        var user = await _users.FindByIdAsync(userId);
        return user is not null && await _users.IsInRoleAsync(user, role);
    }

    private async Task EnsureRoleAsync(string role)
    {
        if (!await _roles.RoleExistsAsync(role))
        {
            await _roles.CreateAsync(new IdentityRole(role));
        }
    }
}
