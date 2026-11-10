using LumaBeauty.Application.Common;
using Microsoft.AspNetCore.Identity;

namespace LumaBeauty.Infrastructure.Identity;

/// <summary>
/// The only code that creates privileged accounts. Public registration can create customers only; roles are
/// assigned here, by the development seeder and by the one-shot administrator setup command.
/// </summary>
public static class AccountProvisioning
{
    public static async Task EnsureRolesAsync(RoleManager<IdentityRole> roles)
    {
        foreach (var role in new[] { AccountRoles.Admin, AccountRoles.Customer })
        {
            if (!await roles.RoleExistsAsync(role))
            {
                await roles.CreateAsync(new IdentityRole(role));
            }
        }
    }

    /// <summary>
    /// Creates an administrator. The password is checked against the identity password policy; the result carries
    /// the policy messages when it is rejected. Never logs or returns the password.
    /// </summary>
    public static async Task<IdentityResult> CreateAdministratorAsync(
        UserManager<ApplicationUser> users,
        string email,
        string password,
        string fullName,
        string? userId = null)
    {
        var admin = new ApplicationUser
        {
            UserName = email,
            Email = email,
            FullName = fullName,
            EmailConfirmed = true
        };

        if (!string.IsNullOrEmpty(userId))
        {
            admin.Id = userId;
        }

        var created = await users.CreateAsync(admin, password);
        if (created.Succeeded)
        {
            await users.AddToRoleAsync(admin, AccountRoles.Admin);
        }

        return created;
    }
}
