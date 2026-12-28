using Vela.Backend;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Version selection, shared by builds and restores. A dictionary takes the place of the cache or the registry.</summary>
public sealed class PackageGraphTests : IDisposable
{
    private const string Source = "https://registry.example/v3/index.json";
    private const string Other = "https://other.example/v3/index.json";
    private readonly string _root = Directory.CreateTempSubdirectory("vela-graph-").FullName;
    private readonly Dictionary<string, string> _available = [];
    private readonly List<VelaPackageRequest> _requests = [];

    [Fact]
    public async Task ADependencyOfAPackageComesFromTheSameRegistry()
    {
        Publish("acme.core", "1.0.0");
        Publish("acme.math", "1.2.0", "acme.core = \"^1.0.0\"");

        var graph = await BuildAsync($"acme.math = {{ version = \"^1.0.0\", source = \"{Source}\" }}");

        Assert.Equal(["acme.core", "acme.math", "demo"], graph.BuildOrder.Select(static package => package.Name));
        Assert.All(_requests, static request => Assert.Equal(Source, request.Source));
    }

    [Fact]
    public async Task TheApplicationChoosesAVersionBeforeItsDependencies()
    {
        Publish("acme.zeta", "1.0.0");
        Publish("acme.alpha", "1.0.0", "acme.zeta = \"^1.0.0\"");

        await BuildAsync("acme.alpha = { version = \"^1.0.0\", source = \"S\" }\nacme.zeta = { version = \"1.0.0\", source = \"S\" }");

        // Following acme.alpha first would ask for acme.zeta ^1.0.0 and could select a version that the application excludes.
        Assert.Equal([("acme.alpha", "^1.0.0"), ("acme.zeta", "1.0.0")], _requests.Select(static request => (request.Name, request.VersionRange)));
    }

    [Fact]
    public async Task TwoIncompatibleRangesAreAnErrorThatNamesBoth()
    {
        Publish("acme.core", "1.0.0");
        Publish("acme.math", "1.0.0", "acme.core = \"^2.0.0\"");

        var failure = await Assert.ThrowsAsync<VelaPackageException>(
            () => BuildAsync("acme.core = { version = \"^1.0.0\", source = \"S\" }\nacme.math = { version = \"^1.0.0\", source = \"S\" }"));

        Assert.Contains("'acme.math' needs 'acme.core' ^2.0.0", failure.Message, StringComparison.Ordinal);
        Assert.Contains("'demo' selected version 1.0.0", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALocalPathInTheApplicationReplacesThePublishedPackage()
    {
        Publish("acme.math", "1.0.0", "acme.core = \"^1.0.0\"");
        WritePackage(Path.Combine(_root, "core"), "acme.core", "1.4.0", "source-library");

        var graph = await BuildAsync("acme.core = { path = \"../core\" }\nacme.math = { version = \"^1.0.0\", source = \"S\" }");

        Assert.Equal("acme.math", Assert.Single(_requests).Name);
        Assert.Equal(Path.Combine(_root, "core"), graph.Packages.Single(static package => package.Name == "acme.core").RootDirectory);
    }

    [Fact]
    public async Task TheSameNameFromTwoRegistriesIsAnError()
    {
        Publish("corp.crypto", "1.0.0");
        Publish("corp.app", "1.0.0", "corp.crypto = \"^1.0.0\"");
        Publish("acme.tools", "1.0.0", "corp.crypto = \"^1.0.0\"");

        var failure = await Assert.ThrowsAsync<VelaPackageException>(() => BuildAsync(
            $"acme.tools = {{ version = \"^1.0.0\", source = \"{Source}\" }}\ncorp.app = {{ version = \"^1.0.0\", source = \"{Other}\" }}"));

        Assert.Contains($"'corp.app' needs 'corp.crypto' from {Other}", failure.Message, StringComparison.Ordinal);
        Assert.Contains($"'acme.tools' uses the one of {Source}", failure.Message, StringComparison.Ordinal);
        Assert.Contains("Declare 'corp.crypto' in the application", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheApplicationMayChooseTheRegistryOfAPackage()
    {
        Publish("corp.crypto", "1.0.0");
        Publish("corp.app", "1.0.0", $"corp.crypto = {{ version = \"^1.0.0\", source = \"{Other}\" }}");
        Publish("acme.tools", "1.0.0", "corp.crypto = \"^1.0.0\"");

        var graph = await BuildAsync(
            $"acme.tools = {{ version = \"^1.0.0\", source = \"{Source}\" }}\ncorp.app = {{ version = \"^1.0.0\", source = \"{Source}\" }}\n"
            + $"corp.crypto = {{ version = \"^1.0.0\", source = \"{Other}\" }}");

        Assert.Equal(Other, _requests.Single(static request => request.Name == "corp.crypto").Source);
        Assert.Equal(4, graph.Packages.Count);
    }

    [Fact]
    public async Task TheBaseAddressAndTheIndexOfARegistryAreTheSame()
    {
        Publish("acme.core", "1.0.0");
        Publish("acme.alpha", "1.0.0", "acme.core = \"^1.0.0\"");
        Publish("acme.beta", "1.0.0", $"acme.core = {{ version = \"^1.0.0\", source = \"{Source}\" }}");

        var graph = await BuildAsync(
            "acme.alpha = { version = \"^1.0.0\", source = \"https://registry.example/v3\" }\nacme.beta = { version = \"^1.0.0\", source = \"https://registry.example/v3/\" }");

        Assert.Equal(4, graph.Packages.Count);
    }

    [Fact]
    public async Task ARegistryPackageCannotUseAPath()
    {
        Publish("acme.math", "1.0.0", "acme.crypto = { path = \"vendor/crypto\" }");
        WritePackage(Path.Combine(_available["acme.math"], "vendor", "crypto"), "acme.crypto", "1.0.0", "source-library");

        var failure = await Assert.ThrowsAsync<VelaPackageException>(() => BuildAsync("acme.math = { version = \"^1.0.0\", source = \"S\" }"));

        Assert.Contains("'acme.math' comes from a registry and uses 'acme.crypto' from the local path", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARegistryPackageCannotNameAnotherRegistry()
    {
        Publish("acme.core", "1.0.0");
        Publish("acme.math", "1.0.0", $"acme.core = {{ version = \"^1.0.0\", source = \"{Other}\" }}");

        var failure = await Assert.ThrowsAsync<VelaPackageException>(
            () => BuildAsync($"acme.math = {{ version = \"^1.0.0\", source = \"{Source}\" }}"));

        Assert.Contains($"'acme.math' comes from {Source} and asks another registry, {Other}, for 'acme.core'", failure.Message, StringComparison.Ordinal);
        Assert.Equal("acme.math", Assert.Single(_requests).Name);
    }

    [Theory]
    [InlineData("^1.0.0", Source, "1.0.0")]
    [InlineData("^1.1.0", Source, null)]
    [InlineData("^1.0.0", Other, null)]
    public async Task TheLockCountsOnlyForTheSameRangeAndRegistry(string lockedRange, string lockedSource, string? expected)
    {
        Publish("acme.math", "1.0.0");

        await BuildAsync(
            $"acme.math = {{ version = \"^1.0.0\", source = \"{Source}\" }}",
            new VelaPackageLockPackage("acme.math", "1.0.0", "source-library", "registry", "", lockedSource, lockedRange));

        Assert.Equal(expected, Assert.Single(_requests).LockedVersion);
    }

    [Theory]
    [InlineData("^1.2.0", "1.4.0", "1.4.0")]
    [InlineData("^1.2.0", "1.0.0", null)]
    [InlineData("^1.2.0", "3.0.0-evil.1", null)]
    [InlineData("^1.2.0", "../../other", null)]
    [InlineData("1.4.0", "1.4.0", "1.4.0")]
    public async Task TheLockCannotNameAVersionOutsideTheRange(string range, string lockedVersion, string? expected)
    {
        Publish("acme.math", "1.4.0");

        await BuildAsync(
            $"acme.math = {{ version = \"{range}\", source = \"{Source}\" }}",
            new VelaPackageLockPackage("acme.math", lockedVersion, "source-library", "registry", "", Source, range));

        Assert.Equal(expected, Assert.Single(_requests).LockedVersion);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private async Task<VelaPackageGraph> BuildAsync(string dependencies, params VelaPackageLockPackage[] locked)
    {
        var application = Path.Combine(_root, "demo");
        WritePackage(application, "demo", "0.1.0", "application", dependencies);
        return await new VelaPackageGraphBuilder(locked.ToDictionary(static entry => entry.Name), (request, _) =>
        {
            _requests.Add(request);
            return ValueTask.FromResult(new VelaLocatedPackage(_available[request.Name], ArchiveSha256: null));
        }).BuildAsync(Path.Combine(application, "vela.toml"));
    }

    private void Publish(string name, string version, string dependencies = "")
    {
        _available[name] = Path.Combine(_root, "cache", name, version);
        WritePackage(_available[name], name, version, "source-library", dependencies);
    }

    private static void WritePackage(string directory, string name, string version, string kind, string dependencies = "")
    {
        Directory.CreateDirectory(Path.Combine(directory, "src"));
        File.WriteAllText(Path.Combine(directory, "vela.toml"), $"[package]\nname = \"{name}\"\nversion = \"{version}\"\nkind = \"{kind}\"\n\n[dependencies]\n{dependencies}\n");
        File.WriteAllText(Path.Combine(directory, "src", kind == "application" ? "main.vela" : "lib.vela"), "fn value() -> Int { return 1; }");
    }
}
