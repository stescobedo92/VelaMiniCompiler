using System.Collections.Concurrent;
using Vela.Backend;
using Vela.Packages;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Version selection, shared by builds and restores. A dictionary takes the place of the cache or the registry.</summary>
public sealed class PackageGraphTests : IDisposable
{
    private const string Source = "https://registry.example/v3/index.json";
    private const string Other = "https://other.example/v3/index.json";
    private readonly string _root = Directory.CreateTempSubdirectory("vela-graph-").FullName;
    private readonly Dictionary<string, List<string>> _available = [];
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
    public async Task TwoPackagesGetTheNewestVersionThatBothAccept()
    {
        Publish("acme.core", "1.2.0");
        Publish("acme.core", "1.2.4");
        Publish("acme.core", "1.5.0", "acme.extra = \"^1.0.0\"");
        Publish("acme.extra", "1.0.0");
        Publish("acme.alpha", "1.0.0", "acme.core = \"^1.0.0\"");
        Publish("acme.beta", "1.0.0", "acme.core = \"~1.2.0\"");
        const string Dependencies = $"acme.alpha = {{ version = \"^1.0.0\", source = \"{Source}\" }}\nacme.beta = {{ version = \"^1.0.0\", source = \"{Source}\" }}";

        var graph = await BuildAsync(Dependencies);

        // Nothing stays of the version that was refused, not even what it needed.
        Assert.Equal([("acme.core", "1.2.4"), ("acme.alpha", "1.0.0"), ("acme.beta", "1.0.0"), ("demo", "0.1.0")], graph.BuildOrder.Select(static package => (package.Name, package.Version)));

        // The lock records the range of whoever asks first, so the next restore finds its entry and starts with that version.
        var core = graph.Registry[graph.BuildOrder.First().ManifestPath];
        Assert.Equal(("^1.0.0", "1.2.4"), (core.VersionRange, core.Version));
        _requests.Clear();
        await BuildAsync(Dependencies, Locked("acme.core", "1.2.4", "^1.0.0"));
        Assert.Equal("1.2.4", Assert.Single(_requests, static request => request.Name == "acme.core").LockedVersion);
    }

    [Fact]
    public async Task ALockedVersionThatANewPackageRefusesIsChosenAgain()
    {
        Publish("acme.core", "1.2.0");
        Publish("acme.core", "1.5.0");
        Publish("acme.beta", "1.0.0", "acme.core = \"~1.2.0\"");

        var graph = await BuildAsync(
            $"acme.core = {{ version = \"^1.0.0\", source = \"{Source}\" }}\nacme.beta = {{ version = \"^1.0.0\", source = \"{Source}\" }}",
            Locked("acme.core", "1.5.0", "^1.0.0"));

        Assert.Equal(["1.2.0", "1.0.0", "0.1.0"], graph.BuildOrder.Select(static package => package.Version));
    }

    [Theory]
    [InlineData("^1.0.0-beta.1", ">=0.9.0", "1.0.0-beta.2")]
    [InlineData("^1.0.0", "^2.0.0", "1.0.0")]
    [InlineData("1.0.0", "2.0.0", "1.0.0")]
    public async Task ThePackagesThatHaveNoVersionInCommonAreNamed(string first, string second, string selected)
    {
        Publish("acme.core", "1.0.0-beta.2");
        Publish("acme.core", "1.0.0");
        Publish("acme.core", "2.0.0");
        _available["acme.core"].RemoveAll(path => selected.Contains('-', StringComparison.Ordinal) && !path.EndsWith(selected, StringComparison.Ordinal));
        Publish("acme.alpha", "1.0.0", $"acme.core = \"{first}\"");
        Publish("acme.beta", "1.0.0", $"acme.core = \"{second}\"");

        var failure = await Assert.ThrowsAsync<VelaPackageException>(
            () => BuildAsync("acme.alpha = { version = \"^1.0.0\", source = \"S\" }\nacme.beta = { version = \"^1.0.0\", source = \"S\" }"));

        Assert.StartsWith($"'acme.beta' needs 'acme.core' {second}, but 'acme.alpha' selected version {selected}. ", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PackagesWrittenToNeverAgreeHaveAnEnd()
    {
        // Each version of the first package asks for another range of the second one, and the other way round.
        for (var version = 0; version < 150; version++)
        {
            Publish("acme.a", $"1.0.{version}", $"acme.b = \"<1.0.{version}\"");
            Publish("acme.b", $"1.0.{version}", $"acme.a = \"<1.0.{version}\"");
        }

        var failure = await Assert.ThrowsAsync<VelaPackageException>(() => BuildAsync("acme.a = { version = \"^1.0.0\", source = \"S\" }"));

        Assert.Contains("needs 'acme.", failure.Message, StringComparison.Ordinal);
        Assert.InRange(_requests.Count, 1, 300);
    }

    [Theory]
    [InlineData("^1.0.0", "^1.0.0", "^1.0.0")]
    [InlineData("^1.0.0", "~1.2.0", "^1.0.0 ~1.2.0")]
    [InlineData("*", "~1.2.0", "~1.2.0")]
    [InlineData("^1.0.0", "1.2.0", "1.2.0")]
    [InlineData("1.2.0", "^2.0.0", null)]
    [InlineData("1.2.0 || ^2.0.0", "^1.0.0 || ^2.1.0", "1.2.0 || ^2.0.0 ^1.0.0 || ^2.0.0 ^2.1.0")]
    [InlineData("1.0.0 - 1.4.0", ">=1.2.0", ">=1.0.0 <=1.4.0 >=1.2.0")]
    public void RangesAreCombined(string first, string second, string? expected) => Assert.Equal(expected, VelaVersionRanges.Intersect([first, second]));

    [Fact]
    public void RangesWithTooManyAlternativesAreNotCombined()
    {
        var many = string.Join("||", Enumerable.Range(0, 5000).Select(static number => $"^{number}.0.0"));

        Assert.Null(VelaVersionRanges.Intersect([many, many + "||*", "*"]));
    }

    [Fact]
    public async Task PackagesArriveAtTheSameTimeAndInAnyOrder()
    {
        Publish("acme.core", "1.0.0");
        Publish("acme.alpha", "1.0.0", "acme.core = \"^1.0.0\"");
        Publish("acme.beta", "1.0.0", "acme.core = \"1.0.0\"");
        var application = WriteApplication("acme.alpha = { version = \"^1.0.0\", source = \"S\" }\nacme.beta = { version = \"^1.0.0\", source = \"S\" }");
        var second = new TaskCompletionSource();
        var requests = new ConcurrentQueue<VelaPackageRequest>();

        var graph = await new VelaPackageGraphBuilder(new Dictionary<string, VelaPackageLockPackage>(), async (request, cancellationToken) =>
        {
            requests.Enqueue(request);
            if (request.Name == "acme.beta")
            {
                second.SetResult();
            }

            // The first one ends only when the second one was asked for.
            await second.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            return Locate(request);
        }).BuildAsync(application);

        Assert.Equal(["acme.core", "acme.alpha", "acme.beta", "demo"], graph.BuildOrder.Select(static package => package.Name));
        Assert.Equal([("acme.alpha", "^1.0.0"), ("acme.beta", "^1.0.0"), ("acme.core", "^1.0.0")], requests.Select(static request => (request.Name, request.VersionRange)));
    }

    [Fact]
    public async Task TheFirstErrorIsReportedAndNothingGoesOnAfterIt()
    {
        var application = WriteApplication("acme.a = { version = \"^1.0.0\", source = \"S\" }\nacme.b = { version = \"^1.0.0\", source = \"S\" }\nacme.c = { version = \"^1.0.0\", source = \"S\" }");
        var failed = new TaskCompletionSource();
        var stopped = false;

        var failure = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => new VelaPackageGraphBuilder(
            new Dictionary<string, VelaPackageLockPackage>(), async (request, cancellationToken) =>
            {
                switch (request.Name)
                {
                    case "acme.a":
                        await failed.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
                        break;
                    case "acme.b":
                        failed.SetResult();
                        break;
                    default:
                        try
                        {
                            await Task.Delay(Timeout.Infinite, cancellationToken);
                        }
                        finally
                        {
                            stopped = true;
                        }

                        break;
                }

                throw new VelaRegistryRestoreException(request.Name);
            }).BuildAsync(application).AsTask());

        Assert.Equal("acme.a", failure.Message);
        Assert.True(stopped);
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
        WritePackage(Path.Combine(_available["acme.math"][0], "vendor", "crypto"), "acme.crypto", "1.0.0", "source-library");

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
        return await new VelaPackageGraphBuilder(locked.ToDictionary(static entry => entry.Name), (request, _) =>
        {
            _requests.Add(request);
            return ValueTask.FromResult(Locate(request));
        }).BuildAsync(WriteApplication(dependencies));
    }

    private string WriteApplication(string dependencies)
    {
        var application = Path.Combine(_root, "demo");
        WritePackage(application, "demo", "0.1.0", "application", dependencies);
        return Path.Combine(application, "vela.toml");
    }

    private static VelaPackageLockPackage Locked(string name, string version, string range) => new(name, version, "source-library", "registry", "", Source, range);

    // The newest version of the range, as a registry chooses it.
    private VelaLocatedPackage Locate(VelaPackageRequest request)
    {
        var wanted = request.LockedVersion ?? request.VersionRange;
        var found = _available[request.Name].Where(path => SemVer.Satisfies(SemVer.Parse(Path.GetFileName(path)), wanted)).MaxBy(static path => SemVer.Parse(Path.GetFileName(path)));
        return new VelaLocatedPackage(found ?? throw new VelaRegistryRestoreException($"No version of '{request.Name}' satisfies '{wanted}'."), ArchiveSha256: null);
    }

    private void Publish(string name, string version, string dependencies = "")
    {
        var directory = Path.Combine(_root, "cache", name, version);
        (_available.TryGetValue(name, out var versions) ? versions : _available[name] = []).Add(directory);
        WritePackage(directory, name, version, "source-library", dependencies);
    }

    private static void WritePackage(string directory, string name, string version, string kind, string dependencies = "")
    {
        Directory.CreateDirectory(Path.Combine(directory, "src"));
        File.WriteAllText(Path.Combine(directory, "vela.toml"), $"[package]\nname = \"{name}\"\nversion = \"{version}\"\nkind = \"{kind}\"\n\n[dependencies]\n{dependencies}\n");
        File.WriteAllText(Path.Combine(directory, "src", kind == "application" ? "main.vela" : "lib.vela"), "fn value() -> Int { return 1; }");
    }
}
