using Vela.DebugAdapter;

return await ProgramEntry.RunAsync(args);

internal static class ProgramEntry
{
    public static async Task<int> RunAsync(string[] arguments)
    {
        if (arguments.Contains("--stdio", StringComparer.Ordinal))
        {
            using var server = new DapServer(Console.OpenStandardInput(), Console.OpenStandardOutput());
            return await server.RunAsync().ConfigureAwait(false);
        }

        Console.Error.WriteLine("Usage: vela-dap --stdio");
        return 2;
    }
}
