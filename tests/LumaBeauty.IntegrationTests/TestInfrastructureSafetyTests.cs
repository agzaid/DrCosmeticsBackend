using System.Net;
using System.Text.RegularExpressions;
using LumaBeauty.IntegrationTests.Infrastructure;
using Microsoft.Data.SqlClient;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// XC-4 and P7.1: test cleanup can only ever drop the exact database a run created, and the application
/// never writes credential material to its logs.
/// </summary>
public sealed class TestInfrastructureSafetyTests : ApiTestBase
{
    private const string ValidSuffix = "0123456789abcdef0123456789abcdef";

    public TestInfrastructureSafetyTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    [Theory]
    [InlineData("LumaBeauty")]
    [InlineData("master")]
    [InlineData("tempdb")]
    [InlineData("LumaBeauty_Test_")]
    [InlineData("LumaBeauty_Test_0123456789abcdef0123456789abcde")]
    [InlineData("LumaBeauty_Test_0123456789abcdef0123456789abcdef0")]
    [InlineData("LumaBeauty_Test_0123456789ABCDEF0123456789ABCDEF")]
    [InlineData("lumabeauty_test_0123456789abcdef0123456789abcdef")]
    [InlineData("LumaBeauty_Test_0123456789abcdef0123456789abcdef\n")]
    [InlineData("LumaBeauty_Test_0123456789abcdef0123456789abcdef ")]
    [InlineData("x LumaBeauty_Test_0123456789abcdef0123456789abcdef")]
    [InlineData("LumaBeauty_Test_0123456789abcdef0123456789abcdef]; DROP DATABASE [master")]
    [InlineData("LumaBeauty_Test_%")]
    [InlineData("")]
    [InlineData(null)]
    public async Task Cleanup_refuses_anything_that_is_not_an_exact_disposable_database_name(string? name)
    {
        Assert.False(TestDatabase.IsDisposable(name));
        await Assert.ThrowsAsync<InvalidOperationException>(() => TestDatabase.DropAsync(name!));
        await Assert.ThrowsAsync<InvalidOperationException>(() => TestDatabase.CreateAsync(name!));
    }

    [Theory]
    [InlineData("Server=localhost;Trusted_Connection=True")]
    [InlineData("Server=.;Trusted_Connection=True")]
    [InlineData("Server=(local);Trusted_Connection=True")]
    [InlineData("Server=127.0.0.1,1433;Trusted_Connection=True")]
    [InlineData("Server=localhost\\SQLEXPRESS;Trusted_Connection=True")]
    [InlineData("Server=tcp:localhost,1433;Trusted_Connection=True")]
    [InlineData("Server=(localdb)\\MSSQLLocalDB;Trusted_Connection=True")]
    public void Local_servers_are_allowed_without_any_opt_in(string connection) =>
        TestDatabase.AssertServerAllowed(connection, allowRemote: null);

    [Theory]
    [InlineData("Server=prod-sql.example.com;Trusted_Connection=True")]
    [InlineData("Server=10.0.0.5,1433;Trusted_Connection=True")]
    [InlineData("Server=tcp:db.corp.local,1433;Trusted_Connection=True")]
    [InlineData("Server=localhost.evil.example.com;Trusted_Connection=True")]
    public void A_remote_server_is_refused_unless_explicitly_allowed(string connection)
    {
        Assert.Throws<InvalidOperationException>(() => TestDatabase.AssertServerAllowed(connection, allowRemote: null));
        Assert.Throws<InvalidOperationException>(() => TestDatabase.AssertServerAllowed(connection, allowRemote: "false"));
        Assert.Throws<InvalidOperationException>(() => TestDatabase.AssertServerAllowed(connection, allowRemote: "1"));

        TestDatabase.AssertServerAllowed(connection, allowRemote: "true");
    }

    [Fact]
    public void Generated_names_are_accepted_by_the_guard()
    {
        Assert.True(TestDatabase.IsDisposable(TestDatabase.NewName()));
        Assert.True(TestDatabase.IsDisposable($"LumaBeauty_Test_{ValidSuffix}"));
    }

    [Fact]
    public async Task Dropping_a_disposable_database_never_touches_an_unrelated_one()
    {
        // A decoy that looks related but is not a disposable test database.
        var decoy = $"LumaBeauty_TestDecoy_{Guid.NewGuid():N}";
        var disposable = TestDatabase.NewName();

        await ExecuteOnMasterAsync($"CREATE DATABASE [{decoy}]", decoy);
        try
        {
            await TestDatabase.CreateAsync(disposable);
            Assert.True(await TestDatabase.ExistsAsync(disposable));

            await TestDatabase.DropAsync(disposable);
            Assert.False(await TestDatabase.ExistsAsync(disposable));
            Assert.True(await TestDatabase.ExistsAsync(decoy));

            await Assert.ThrowsAsync<InvalidOperationException>(() => TestDatabase.DropAsync(decoy));
            Assert.True(await TestDatabase.ExistsAsync(decoy));

            // Dropping a database that is already gone is a no-op, not an error and not a wider drop.
            await TestDatabase.DropAsync(disposable);
            Assert.True(await TestDatabase.ExistsAsync(decoy));
        }
        finally
        {
            await ExecuteOnMasterAsync(
                $"IF DB_ID(N'{decoy}') IS NOT NULL BEGIN ALTER DATABASE [{decoy}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{decoy}]; END",
                decoy);
            await TestDatabase.DropAsync(disposable);
        }
    }

    private static async Task ExecuteOnMasterAsync(string sql, string guardedName)
    {
        if (!Regex.IsMatch(guardedName, @"\ALumaBeauty_TestDecoy_[0-9a-f]{32}\z"))
        {
            throw new InvalidOperationException("Decoy helper refuses an unexpected name.");
        }

        await using var connection = new SqlConnection($"{TestDatabase.ServerConnectionString};Database=master");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task Application_logs_never_contain_credentials_tokens_or_connection_secrets()
    {
        const string password = "Sup3r-Secret-Login-Pass!";
        const string wrongPassword = "Wr0ng-Secret-Guess-Pass!";
        const string signingKey = "integration-test-signing-key-0123456789abcdef";

        Fixture.Logs.Clear();

        var email = $"hygiene-{Guid.NewGuid():N}@example.com";
        await CreateUserAsync(email, password);

        var customer = NewSession();
        await customer.RefreshCsrfAsync();
        var wrong = await customer.SendAsync(
            HttpMethod.Post, "/api/v1/auth/login", new { email, password = wrongPassword });
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        await customer.LoginAsync(email, password);

        var items = new[] { ("var-1-2", 1) };
        var quote = await customer.QuoteAsync(items);
        var quoteToken = quote["quoteToken"]!.GetValue<string>();
        var placed = await customer.PlaceOrderAsync(quoteToken, NewIdempotencyKey(), items);
        Assert.Equal(HttpStatusCode.Created, placed.StatusCode);

        var guest = NewSession();
        await guest.CreateGuestSessionAsync();
        var guestQuote = await guest.QuoteAsync(items);
        var guestPlaced = await guest.PlaceOrderAsync(
            guestQuote["quoteToken"]!.GetValue<string>(), NewIdempotencyKey(), items);
        Assert.Equal(HttpStatusCode.Created, guestPlaced.StatusCode);

        // Provoke the unhandled-exception path too: its log entry carries the exception, never the request body.
        Fixture.Faults.Reset();
        Fixture.Faults.Arm(
            FaultPhase.BeforeCommit,
            () => new InvalidOperationException("simulated failure"),
            operation: "log-hygiene");
        var failed = await customer.PlaceOrderAsync(
            quoteToken, NewIdempotencyKey(), items, testOperation: "log-hygiene");
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Fixture.Faults.Reset();

        var secrets = new List<string> { password, wrongPassword, signingKey, quoteToken };
        foreach (var cookie in customer.SetCookieValues.Concat(guest.SetCookieValues))
        {
            var pair = cookie.Split(';')[0];
            var separator = pair.IndexOf('=');
            if (separator > 0 && pair[(separator + 1)..].Length >= 16)
            {
                secrets.Add(pair[(separator + 1)..]);
            }
        }

        secrets.Add(customer.Csrf);
        secrets.Add(guest.Csrf);

        Assert.Contains(secrets, secret => secret.Length > 40); // cookie and token values were really collected

        var logText = Fixture.Logs.Text;
        Assert.NotEmpty(Fixture.Logs.Entries);
        Assert.Contains("simulated failure", logText); // the failure path really ran and was logged

        foreach (var secret in secrets)
        {
            Assert.DoesNotContain(secret, logText);
        }

        Assert.DoesNotContain("Password=", logText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Pwd=", logText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Fixture.ApplicationConnectionString, logText);
    }

    [Fact]
    public void The_test_connection_string_carries_no_password()
    {
        var connection = new SqlConnectionStringBuilder(Fixture.ApplicationConnectionString);

        Assert.True(connection.IntegratedSecurity || string.IsNullOrEmpty(connection.Password));
        Assert.Equal(Fixture.DatabaseName, connection.InitialCatalog);
        Assert.True(TestDatabase.IsDisposable(connection.InitialCatalog));
    }
}
