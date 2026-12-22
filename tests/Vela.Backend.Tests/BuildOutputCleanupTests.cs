using Vela.Backend;
using Xunit;

namespace Vela.Backend.Tests;

public sealed class BuildOutputCleanupTests
{
    [Fact]
    public void WebAssemblyAotPackagesExactlyOneCopyAndChecksTheCompressedBytes()
    {
        var directory = Directory.CreateTempSubdirectory("vela-pack-");
        try
        {
            var framework = directory.CreateSubdirectory("_framework");
            var module = Path.Combine(framework.FullName, "demo.wasm");
            byte[] original = [0, 97, 115, 109, 1, 0, 0, 0];
            File.WriteAllBytes(module, original);
            var loader = VelaBuildService.PackBrowserModules(directory.FullName);
            var packed = File.ReadAllBytes(module + ".bin");
            Assert.False(File.Exists(module));
            Assert.Contains("demo.wasm", loader, StringComparison.Ordinal);
            Assert.Contains(Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(packed)).Replace("+", "\\u002B", StringComparison.Ordinal),
                loader, StringComparison.Ordinal);
            using var gzip = new System.IO.Compression.GZipStream(new MemoryStream(packed), System.IO.Compression.CompressionMode.Decompress);
            using var decoded = new MemoryStream();
            gzip.CopyTo(decoded);
            Assert.Equal(original, decoded.ToArray());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void BrowserRepublishPreservesUserChangesAndPrunesOnlyPreviousUnmodifiedAssets()
    {
        var root = Directory.CreateTempSubdirectory("vela-web-publish-");
        try
        {
            var source = root.CreateSubdirectory("source").FullName;
            var output = root.CreateSubdirectory("site").FullName;
            var stamp = Path.Combine(root.FullName, "stamp");
            var sourceAssets = Directory.CreateDirectory(Path.Combine(source, "_framework")).FullName;
            var outputAssets = Directory.CreateDirectory(Path.Combine(output, "_framework")).FullName;
            File.WriteAllText(Path.Combine(source, "index.html"), "generated");
            File.WriteAllText(Path.Combine(output, "index.html"), "custom");
            Assert.Equal("index.html", new VelaBrowserAssets(output, stamp).Check(source));
            File.Copy(Path.Combine(source, "index.html"), Path.Combine(output, "index.html"), true);
            foreach (var name in new[] { "previous.wasm", "edited.js" })
            {
                File.WriteAllText(Path.Combine(sourceAssets, name), "first");
                File.WriteAllText(Path.Combine(outputAssets, name), "first");
            }

            var first = new VelaBrowserAssets(output, stamp);
            Assert.Null(first.Check(source));
            first.Complete();
            File.WriteAllText(Path.Combine(outputAssets, "edited.js"), "my changes");
            File.WriteAllText(Path.Combine(outputAssets, "custom.wasm"), "my app");
            File.WriteAllText(Path.Combine(sourceAssets, "edited.js"), "replacement");
            Assert.Equal(Path.Combine("_framework", "edited.js"), new VelaBrowserAssets(output, stamp).Check(source));
            File.Delete(Path.Combine(sourceAssets, "edited.js"));
            File.Delete(Path.Combine(sourceAssets, "previous.wasm"));
            var second = new VelaBrowserAssets(output, stamp);
            Assert.Null(second.Check(source));
            second.Complete();
            Assert.False(File.Exists(Path.Combine(outputAssets, "previous.wasm")));
            Assert.Equal("my changes", File.ReadAllText(Path.Combine(outputAssets, "edited.js")));
            Assert.Equal("my app", File.ReadAllText(Path.Combine(outputAssets, "custom.wasm")));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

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
