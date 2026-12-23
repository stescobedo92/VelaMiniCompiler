using Vela.Backend;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

public sealed class ProjectTemplateTests
{
    [Theory]
    [InlineData("console", "application", "main.vela")]
    [InlineData("api", "application", "main.vela")]
    [InlineData("library", "library", "lib.vela")]
    [InlineData("gui", "application", "main.vela")]
    [InlineData("app", "application", "main.vela")]
    [InlineData("kernel", "application", "main.vela")]
    [InlineData("realtime", "application", "main.vela")]
    [InlineData("package", "source-library", "lib.vela")]
    public void BuiltInTemplatesResolveAsPackages(string template, string expectedKind, string sourceFile)
    {
        var directory = CreateDirectory();
        try
        {
            var root = VelaProjectTemplate.Create(template, "acme.sample", directory);

            Assert.True(File.Exists(Path.Combine(root, "src", sourceFile)));
            Assert.True(File.Exists(Path.Combine(root, "README.md")));
            var graph = VelaPackageResolver.Resolve(root);
            Assert.Equal("acme.sample", graph.Root.Name);
            Assert.Equal(expectedKind, File.ReadAllText(Path.Combine(root, "vela.toml")).Contains($"kind = \"{expectedKind}\"", StringComparison.Ordinal) ? expectedKind : "mismatch");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void TheAppTemplateCompilesAndTakesTheNameOfTheProject()
    {
        var directory = CreateDirectory();
        try
        {
            var root = VelaProjectTemplate.Create("app", "My-Notes", directory);
            var description = File.ReadAllText(Path.Combine(root, "src", "main.app.json"));
            Assert.Contains("\"title\": \"My-Notes\"", description, StringComparison.Ordinal);
            Assert.Contains("\"id\": \"org.vela.my_notes\"", description, StringComparison.Ordinal);
            var source = Path.Combine(root, "src", "main.vela");
            var compilation = VelaCompiler.Compile(new SourceText(File.ReadAllText(source), source));
            Assert.Empty(compilation.Diagnostics);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void CreateRejectsNonEmptyDirectoriesAndUnknownTemplates()
    {
        var directory = CreateDirectory();
        try
        {
            var occupied = Path.Combine(directory, "demo");
            Directory.CreateDirectory(occupied);
            File.WriteAllText(Path.Combine(occupied, "keep.txt"), "keep");

            Assert.Throws<VelaPackageException>(() => VelaProjectTemplate.Create("console", "demo", directory));
            Assert.Throws<VelaPackageException>(() => VelaProjectTemplate.Create("unknown", "demo2", directory));
            Assert.Equal("keep", File.ReadAllText(Path.Combine(occupied, "keep.txt")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("src/main.vela", true)]
    [InlineData("vela.toml", true)]
    [InlineData("vela.lock", false)]
    [InlineData("src/obj/generated.vela", false)]
    [InlineData("README.md", false)]
    public void WatchFilterAcceptsOnlyRelevantSourceChanges(string path, bool expected) =>
        Assert.Equal(expected, VelaWatchFilter.IsRelevant(path));

    private static string CreateDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "vela-backend-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}
