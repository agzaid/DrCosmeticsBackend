using LumaBeauty.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;

namespace LumaBeauty.Api.Hosting;

/// <summary>
/// One-shot administrator creation: <c>dotnet LumaBeauty.Api.dll --setup-admin</c>. It runs against the same
/// configuration as the site, creates the account and exits; the long-running application never needs the setup
/// password. The e-mail comes from <c>AdminSetup:Email</c> and the password from <c>AdminSetup:Password</c>
/// (environment or user-secrets); anything missing is asked for on the console with the password hidden. The
/// password is never echoed, logged or written anywhere.
/// </summary>
public static class AdminSetupCommand
{
    public const string Flag = "--setup-admin";

    public static async Task<int> RunAsync(IServiceProvider services, IConfiguration configuration)
    {
        var email = configuration["AdminSetup:Email"];
        var password = configuration["AdminSetup:Password"];

        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrEmpty(password))
        {
            if (Console.IsInputRedirected)
            {
                await Console.Error.WriteLineAsync(
                    "AdminSetup:Email and AdminSetup:Password are required when input is not interactive.");
                return 2;
            }

            email = string.IsNullOrWhiteSpace(email) ? Prompt("Administrator e-mail: ") : email;
            password = string.IsNullOrEmpty(password) ? PromptSecret("Password: ") : password;
        }

        email = email.Trim();
        if (!email.Contains('@') || email.StartsWith('@') || email.EndsWith('@'))
        {
            await Console.Error.WriteLineAsync("The administrator e-mail address is not valid.");
            return 2;
        }

        using var scope = services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

        await AccountProvisioning.EnsureRolesAsync(scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>());

        if (await users.FindByEmailAsync(email) is not null)
        {
            await Console.Error.WriteLineAsync($"An account for {email} already exists. Nothing was changed.");
            return 1;
        }

        var created = await AccountProvisioning.CreateAdministratorAsync(
            users, email, password, configuration["AdminSetup:FullName"] ?? "Store Administrator");

        if (!created.Succeeded)
        {
            await Console.Error.WriteLineAsync("The account was not created:");
            foreach (var error in created.Errors)
            {
                await Console.Error.WriteLineAsync($" - {error.Description}");
            }

            return 1;
        }

        await Console.Out.WriteLineAsync($"Administrator account created for {email}.");
        await Console.Out.WriteLineAsync("Remove AdminSetup:Password from every configuration source now.");
        return 0;
    }

    private static string Prompt(string label)
    {
        Console.Write(label);
        return Console.ReadLine() ?? string.Empty;
    }

    private static string PromptSecret(string label)
    {
        Console.Write(label);
        var secret = new System.Text.StringBuilder();

        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                Console.WriteLine();
                return secret.ToString();
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (secret.Length > 0)
                {
                    secret.Length--;
                }

                continue;
            }

            if (!char.IsControl(key.KeyChar))
            {
                secret.Append(key.KeyChar);
            }
        }
    }
}
