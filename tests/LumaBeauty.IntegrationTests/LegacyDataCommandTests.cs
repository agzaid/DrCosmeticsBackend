using LumaBeauty.Infrastructure.Seed;

namespace LumaBeauty.IntegrationTests;

/// <summary>The command layer's contract that needs no reachable database: usage errors and credential hygiene.</summary>
public sealed class LegacyDataCommandTests : IAsyncLifetime
{
    private const string Password = "Sup3rSecret!";

    // Nothing listens on port 1, so connecting is refused immediately.
    private static readonly string UnreachableServer =
        $"Server=127.0.0.1,1;Database=LumaBeauty_Test_{new string('a', 32)};User ID=sa;Password={Password};Connect Timeout=1;Encrypt=False";

    private string _source = string.Empty;

    public async Task InitializeAsync()
    {
        _source = await LegacyTestTool.WriteSourceAsync(await LegacyTestTool.LoadDatasetAsync());
    }

    public Task DisposeAsync()
    {
        File.Delete(_source);
        return Task.CompletedTask;
    }

    [Theory]
    [InlineData("import")]
    [InlineData("reconcile")]
    public async Task The_connection_password_is_never_printed_when_the_server_is_unreachable(string command)
    {
        var run = await LegacyTestTool.RunAsync([command, "--source", _source, "--connection", UnreachableServer]);

        Assert.Equal(2, run.ExitCode);
        Assert.DoesNotContain(Password, run.All);
        Assert.Contains("127.0.0.1,1", run.Output);
    }

    [Fact]
    public async Task The_password_from_the_environment_is_never_printed()
    {
        var run = await LegacyTestTool.RunAsync(
            ["import", "--source", _source],
            new Dictionary<string, string> { ["LUMA_CONNECTION"] = UnreachableServer.Replace("Password=", "Pwd=", StringComparison.Ordinal) });

        Assert.Equal(2, run.ExitCode);
        Assert.Contains("Failed:", run.Error);
        Assert.DoesNotContain(Password, run.All);
    }

    [Fact]
    public async Task A_password_that_ends_up_in_an_error_message_is_masked()
    {
        var run = await LegacyTestTool.RunAsync(
            ["import", "--source", _source, "--connection", "Server=x;Database=d;Password=Sup3rSecret!;NoSuchKeyword=1"]);
        var stray = await LegacyTestTool.RunAsync(["import", "Server=x;Pwd=Sup3rSecret!"]);

        Assert.Equal(2, run.ExitCode);
        Assert.Equal(2, stray.ExitCode);
        Assert.DoesNotContain(Password, run.All);
        Assert.DoesNotContain(Password, stray.All);
    }

    [Fact]
    public async Task A_missing_source_file_is_a_failure_not_a_mismatch()
    {
        var run = await LegacyTestTool.RunAsync(
            ["reconcile", "--source", Path.Combine(Path.GetTempPath(), "luma-no-such-db.json"), "--connection", UnreachableServer]);

        Assert.Equal(2, run.ExitCode);
        Assert.DoesNotContain(Password, run.All);
    }

    [Theory]
    [InlineData("")]
    [InlineData("frobnicate --source x")]
    [InlineData("import --connection Server=x;Database=d")]
    [InlineData("import --source x")]
    [InlineData("import --source x --connection Server=x;Database=d --scope everything")]
    [InlineData("import --source x --connection Server=x;Database=d --ignore-stock")]
    [InlineData("reconcile --source x --connection Server=x;Database=d --dry-run")]
    public async Task Usage_errors_exit_with_code_two(string commandLine)
    {
        var args = commandLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        var run = await LegacyTestTool.RunAsync(args);

        Assert.Equal(2, run.ExitCode);
        Assert.Contains("Usage:", run.Error);
    }

    [Fact]
    public async Task Help_prints_usage_and_succeeds()
    {
        var run = await LegacyTestTool.RunAsync(["--help"]);

        Assert.Equal(0, run.ExitCode);
        Assert.Contains("reconcile", run.Output);
    }
}
