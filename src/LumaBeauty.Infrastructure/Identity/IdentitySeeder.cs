using LumaBeauty.Application.Common;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LumaBeauty.Infrastructure.Identity;

public sealed record AdminSetupOptions(string? Email, string? Password, string? UserId);

public sealed record DemoSeedOptions(bool Enabled, string? CustomerPassword);

/// <summary>
/// Controlled account provisioning. Passwords come from configuration (user-secrets/environment),
/// never from source. Roles are created here; public registration can only create customers.
/// </summary>
public static class IdentitySeeder
{
    public static async Task SeedAsync(
        IServiceProvider services,
        IConfiguration configuration,
        ILogger logger,
        CancellationToken cancellationToken = default)
    {
        using var scope = services.CreateScope();
        var provider = scope.ServiceProvider;

        await AccountProvisioning.EnsureRolesAsync(provider.GetRequiredService<RoleManager<IdentityRole>>());

        var users = provider.GetRequiredService<UserManager<ApplicationUser>>();

        var adminEmail = configuration["AdminSetup:Email"];
        var adminPassword = configuration["AdminSetup:Password"];
        if (!string.IsNullOrWhiteSpace(adminEmail) && !string.IsNullOrWhiteSpace(adminPassword))
        {
            var existing = await users.FindByEmailAsync(adminEmail);
            if (existing is null)
            {
                var created = await AccountProvisioning.CreateAdministratorAsync(
                    users,
                    adminEmail,
                    adminPassword,
                    configuration["AdminSetup:FullName"] ?? "Dr Cosmetics Administrator",
                    configuration["AdminSetup:UserId"] is { Length: > 0 } adminId ? adminId : "user-admin");

                if (created.Succeeded)
                {
                    logger.LogInformation("Provisioned administrator {Email}", adminEmail);
                }
                else
                {
                    logger.LogWarning(
                        "Administrator provisioning failed: {Errors}",
                        string.Join("; ", created.Errors.Select(error => error.Description)));
                }
            }
            else if (!await users.IsInRoleAsync(existing, AccountRoles.Admin))
            {
                await users.AddToRoleAsync(existing, AccountRoles.Admin);
            }
        }

        // Demo customer mirroring the prototype record, only when an explicit development password exists.
        var demoPassword = configuration["DemoSeed:CustomerPassword"];
        if (configuration.GetValue<bool>("DemoSeed:Enabled") && !string.IsNullOrWhiteSpace(demoPassword))
        {
            const string demoEmail = "sarah@example.com";
            var existing = await users.FindByEmailAsync(demoEmail);
            if (existing is null)
            {
                var customer = new ApplicationUser
                {
                    Id = "user-customer",
                    UserName = demoEmail,
                    Email = demoEmail,
                    FullName = "Sarah Ahmed",
                    MobileNumber = "01012345678",
                    EmailConfirmed = true
                };

                var created = await users.CreateAsync(customer, demoPassword);
                if (created.Succeeded)
                {
                    await users.AddToRoleAsync(customer, AccountRoles.Customer);
                    logger.LogInformation("Provisioned demo customer {Email}", demoEmail);
                }
                else
                {
                    logger.LogWarning(
                        "Demo customer provisioning failed: {Errors}",
                        string.Join("; ", created.Errors.Select(error => error.Description)));
                }
            }
        }
    }
}
