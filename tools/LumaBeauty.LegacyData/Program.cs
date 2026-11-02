using System.Text;

namespace LumaBeauty.LegacyData;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };

        return await LegacyDataCommands.RunAsync(
            args, Console.Out, Console.Error, Environment.GetEnvironmentVariable, cancellation.Token);
    }
}
