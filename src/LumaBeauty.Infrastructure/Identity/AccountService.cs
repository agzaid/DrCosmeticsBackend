using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using Microsoft.AspNetCore.Identity;

namespace LumaBeauty.Infrastructure.Identity;

public sealed class AccountService : IAccountService
{
    private readonly UserManager<ApplicationUser> _users;
    private readonly RoleManager<IdentityRole> _roles;
    private readonly PasswordResetThrottle _resetThrottle;
    private readonly IClock _clock;

    public AccountService(
        UserManager<ApplicationUser> users,
        RoleManager<IdentityRole> roles,
        PasswordResetThrottle resetThrottle,
        IClock clock)
    {
        _users = users;
        _roles = roles;
        _resetThrottle = resetThrottle;
        _clock = clock;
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

        await EnsureRoleAsync(AccountRoles.Customer);
        await _users.AddToRoleAsync(user, AccountRoles.Customer);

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
            // A block lasts until an administrator lifts it. The customer is told so, but only once they have proved the
            // account is theirs: anyone else gets the answer a wrong password gets. A password tried against a locked
            // account is never counted as a failure, because counting it would end the block early.
            return CustomerAccessRules.Classify(user.LockoutEnd, DateTimeOffset.UtcNow) == CustomerAccess.Blocked
                ? new CredentialCheckResult(false, null, false, Blocked: await _users.CheckPasswordAsync(user, password))
                : new CredentialCheckResult(false, null, true);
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
        var role = roles.Contains(AccountRoles.Admin) ? AccountRoles.Admin : AccountRoles.Customer;

        return new AccountProfile(user.Id, user.Email ?? string.Empty, user.FullName, user.MobileNumber, role);
    }

    public async Task<bool> HasRoleAsync(
        string userId, string role, CancellationToken cancellationToken = default)
    {
        var user = await _users.FindByIdAsync(userId);
        return user is not null && await _users.IsInRoleAsync(user, role);
    }

    public async Task<PasswordResetTicket?> CreatePasswordResetTicketAsync(
        string email, CancellationToken cancellationToken = default)
    {
        var user = await _users.FindByEmailAsync(email);
        if (user is null || IsBlocked(user) || !_resetThrottle.TryAcquire(user.Id, _clock.UtcNow))
        {
            return null;
        }

        var token = await _users.GeneratePasswordResetTokenAsync(user);
        return new PasswordResetTicket(user.Email ?? email, user.FullName, token);
    }

    public async Task<PasswordResetResult> ResetPasswordAsync(
        string email, string token, string newPassword, CancellationToken cancellationToken = default)
    {
        var invalid = new PasswordResetResult(false, true, Array.Empty<string>());

        var user = await _users.FindByEmailAsync(email);
        if (user is null || IsBlocked(user))
        {
            return invalid;
        }

        // The token is checked before the password, and only a password that passes the policy rotates the security
        // stamp: a refused password leaves the token usable, a successful one ends it and every session of the account.
        var result = await _users.ResetPasswordAsync(user, token, newPassword);
        if (!result.Succeeded)
        {
            return result.Errors.Any(error => error.Code == nameof(IdentityErrorDescriber.InvalidToken))
                ? invalid
                : new PasswordResetResult(false, false, result.Errors.Select(error => error.Description).ToList());
        }

        // The owner has just proved the address and chosen a new password: wrong guesses at the old one no longer
        // count, and a lockout that was only the automatic one ends (an administrator's block was refused above).
        await _users.ResetAccessFailedCountAsync(user);
        await _users.SetLockoutEndDateAsync(user, null);

        return new PasswordResetResult(true, false, Array.Empty<string>());
    }

    private async Task EnsureRoleAsync(string role)
    {
        if (!await _roles.RoleExistsAsync(role))
        {
            await _roles.CreateAsync(new IdentityRole(role));
        }
    }

    private bool IsBlocked(ApplicationUser user) =>
        CustomerAccessRules.Classify(user.LockoutEnd, _clock.UtcNow) == CustomerAccess.Blocked;
}
