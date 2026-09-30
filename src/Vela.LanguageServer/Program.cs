using System.Text.Json;
using System.Text.Json.Serialization;
using Vela.LanguageServer;

return await ProgramEntry.RunAsync(args);

internal static class ProgramEntry
{
    public static async Task<int> RunAsync(string[] arguments)
    {
        if (arguments.Contains("--stdio", StringComparer.Ordinal))
        {
            using var server = new LspServer(Console.OpenStandardInput(), Console.OpenStandardOutput());
            return await server.RunAsync().ConfigureAwait(false);
        }

        var checkFileIndex = Array.IndexOf(arguments, "--check-file");
        if (checkFileIndex >= 0)
        {
            var filePath = checkFileIndex + 1 < arguments.Length ? arguments[checkFileIndex + 1] : null;
            if (string.IsNullOrWhiteSpace(filePath))
            {
                Console.Error.WriteLine("--check-file requires a path argument.");
                return 2;
            }

            return CheckFile(filePath);
        }

        Console.Error.WriteLine("Usage: vela-lsp --stdio | --check-file <path>");
        return 2;
    }

    private static int CheckFile(string filePath)
    {
        if (!File.Exists(filePath))
        {
            Console.Error.WriteLine($"File not found: {filePath}");
            return 2;
        }

        var compilation = VelaWorkspace.CompileFile(filePath);
        var reports = VelaWorkspace.BuildDiagnosticReports(compilation);
        Console.WriteLine(JsonSerializer.Serialize(reports, CheckFileJsonContext.Default.IReadOnlyListDiagnosticReport));
        return 0;
    }
}

/// <summary>Source-generated serialization for <c>--check-file</c>, so the server publishes with Native AOT.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(IReadOnlyList<DiagnosticReport>))]
internal sealed partial class CheckFileJsonContext : JsonSerializerContext;
