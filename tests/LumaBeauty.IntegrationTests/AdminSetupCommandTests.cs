using System.Net;
using LumaBeauty.Api.Hosting;
using LumaBeauty.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace LumaBeauty.IntegrationTests;

[CollectionDefinition("Console", DisableParallelization = true)]
public sealed class ConsoleCollection;

/// <summary>
/// The one-shot <c>--setup-admin</c> command that creates the first administrator in a deployment. It redirects the
/// process console, so it runs alone (never in parallel with other test classes).
/// </summary>
[Collection("Console")]
public sealed class AdminSetupCommandTests : ApiTestBase
{
    private const string Password = "Initial-Admin-Pass-42";

    public AdminSetupCommandTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private async Task<(int Exit, string Out, string Error)> RunAsync(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var originalOut = Console.Out;
        var originalError = Console.Error;
        var output = new StringWriter();
        var error = new StringWriter();
        Console.SetOut(output);
        Console.SetError(error);

        try
        {
            var exit = await AdminSetupCommand.RunAsync(Fixture.Services, configuration);
            return (exit, output.ToString(), error.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    [Fact]
    public async Task Creates_an_administrator_who_can_sign_in_without_ever_echoing_the_password()
    {
        var email = $"owner-{Guid.NewGuid():N}@store.example.com";
        Fixture.Logs.Clear();

        var (exit, output, error) = await RunAsync(new Dictionary<string, string?>
        {
            ["AdminSetup:Email"] = email,
            ["AdminSetup:Password"] = Password,
            ["AdminSetup:FullName"] = "Store Owner"
        });

        Assert.Equal(0, exit);
        Assert.Contains(email, output);
        Assert.DoesNotContain(Password, output + error + Fixture.Logs.Text);

        using (var scope = Fixture.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var admin = await users.FindByEmailAsync(email);
            Assert.NotNull(admin);
            Assert.True(admin.EmailConfirmed);
            Assert.Equal("Store Owner", admin.FullName);
            Assert.Equal(new[] { "admin" }, await users.GetRolesAsync(admin));
        }

        var session = NewSession();
        await session.LoginAsync(email, Password);
        var metrics = await session.Client.GetAsync("/api/v1/admin/metrics");
        Assert.Equal(HttpStatusCode.OK, metrics.StatusCode);
    }

    [Fact]
    public async Task Refuses_an_existing_account_and_leaves_its_password_alone()
    {
        var email = $"existing-{Guid.NewGuid():N}@store.example.com";
        Assert.Equal(0, (await RunAsync(new() { ["AdminSetup:Email"] = email, ["AdminSetup:Password"] = Password })).Exit);

        var (exit, _, error) = await RunAsync(new()
        {
            ["AdminSetup:Email"] = email,
            ["AdminSetup:Password"] = "A-Different-Pass-99"
        });

        Assert.Equal(1, exit);
        Assert.Contains("already exists", error);
        await NewSession().LoginAsync(email, Password);
    }

    [Fact]
    public async Task A_password_that_breaks_the_policy_creates_nothing()
    {
        var email = $"weak-{Guid.NewGuid():N}@store.example.com";

        var (exit, _, error) = await RunAsync(new() { ["AdminSetup:Email"] = email, ["AdminSetup:Password"] = "short" });

        Assert.Equal(1, exit);
        Assert.Contains("at least 8", error);
        using var scope = Fixture.Services.CreateScope();
        Assert.Null(await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email));
    }

    [Theory]
    [InlineData("not-an-email")]
    [InlineData("@store.example.com")]
    [InlineData("owner@")]
    public async Task An_invalid_address_is_a_usage_error(string email)
    {
        var (exit, _, error) = await RunAsync(new() { ["AdminSetup:Email"] = email, ["AdminSetup:Password"] = Password });

        Assert.Equal(2, exit);
        Assert.Contains("not valid", error);
    }

    [Fact]
    public async Task Without_input_it_does_not_hang_waiting_for_a_prompt()
    {
        Assert.True(Console.IsInputRedirected, "This test expects a non-interactive test host.");

        var (exit, _, error) = await RunAsync(new Dictionary<string, string?>());

        Assert.Equal(2, exit);
        Assert.Contains("AdminSetup:Email and AdminSetup:Password", error);
    }
}
