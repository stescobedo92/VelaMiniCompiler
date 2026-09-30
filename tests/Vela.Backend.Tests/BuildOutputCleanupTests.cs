using Vela.Backend;
using Xunit;

namespace Vela.Backend.Tests;

public sealed class BuildOutputCleanupTests
{
    [Fact]
    public void CleanupRemovesOnlyDebugCompanionsOfPublishedArtifacts()
    {
        var directory = Path.Combine(Path.GetTempPath(), "vela-backend-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string[] stale = ["app.pdb", "app.dbg", "Vela.Runtime.xml", "libmath.so.dbg"];
            string[] userFiles = ["config.xml", "notes.pdb", "app.json"];
            foreach (var name in stale.Concat(userFiles))
            {
                File.WriteAllText(Path.Combine(directory, name), name);
            }

            VelaBuildService.RemoveObsoleteDebugArtifacts(directory, ["app.exe", "Vela.Runtime.dll", "libmath.so", Path.Combine("runtimes", "config.dll")]);

            Assert.All(stale, name => Assert.False(File.Exists(Path.Combine(directory, name)), name));
            Assert.All(userFiles, name => Assert.True(File.Exists(Path.Combine(directory, name)), name));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
