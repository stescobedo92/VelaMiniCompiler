using System.Diagnostics;
using Vela.Backend;
using Xunit;

namespace Vela.Cli.Tests;

public sealed class CleanCommandTests
{
    [Fact]
    public async Task CleanKeepsOtherFilesOfAChosenDirectory()
    {
        var chosen = Directory.CreateTempSubdirectory("vela-clean-").FullName;
        try
        {
            var notes = Path.Combine(chosen, "notes.txt");
            var stored = Path.Combine(chosen, "vela-build", "declarations", "old.bin");
            Directory.CreateDirectory(Path.GetDirectoryName(stored)!);
            await File.WriteAllTextAsync(notes, "keep");
            await File.WriteAllTextAsync(stored, "remove");

            var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "vela.exe" : "vela"), ["clean"])
            {
                RedirectStandardOutput = true
            };
            start.Environment[VelaBuildService.CacheDirectoryVariable] = chosen;
            using var process = Process.Start(start)!;
            var output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();

            Assert.True(process.ExitCode == 0, output);
            Assert.True(File.Exists(notes), output);
            Assert.False(File.Exists(stored), output);
        }
        finally
        {
            if (Directory.Exists(chosen))
            {
                Directory.Delete(chosen, recursive: true);
            }
        }
    }
}
