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
    private readonly HashSet<string> _withdrawn = [];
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

        Assert.Contains("were chosen 100 times", failure.Message, StringComparison.Ordinal);
        Assert.InRange(_requests.Count, 1, 300);
    }

    [Theory]
    [InlineData("acme.alpha", "acme.beta")]
    [InlineData("acme.beta", "acme.alpha")]
    public async Task APrereleaseNeedsTheConsentOfEveryPackage(string stable, string preview)
    {
        Publish("acme.core", "1.4.0");
        Publish("acme.core", "1.5.0-rc.2");
        Publish(stable, "1.0.0", "acme.core = \"^1.0.0\"");
        Publish(preview, "1.0.0", "acme.core = \">=1.5.0-rc.1\"");
        const string Dependencies = "acme.alpha = { version = \"^1.0.0\", source = \"S\" }\nacme.beta = { version = \"^1.0.0\", source = \"S\" }";

        var failure = await Assert.ThrowsAsync<VelaPackageException>(() => BuildAsync(Dependencies));

        Assert.Contains("needs 'acme.core'", failure.Message, StringComparison.Ordinal);
        Publish("acme.core", "1.5.0");
        Assert.Equal("1.5.0", Version(await BuildAsync(Dependencies), "acme.core"));
    }

    [Theory]
    [InlineData("^1.0.0", true)]
    [InlineData("^1.0.0", false)]
    [InlineData("^1.5.0", true)]
    [InlineData("^1.5.0", false)]
    public async Task APackageThatIsNoLongerInTheGraphHoldsNothingBack(string range, bool coreFirst)
    {
        // The newest acme.a needs an old acme.core, but acme.b does not accept that acme.a.
        Publish("acme.core", "1.2.0");
        Publish("acme.core", "1.5.0");
        Publish("acme.a", "1.0.0", $"acme.core = \"{range}\"");
        Publish("acme.a", "1.1.0", "acme.core = \"~1.2.0\"");
        Publish("acme.b", "1.0.0", "acme.a = \"1.0.0\"");
        const string Core = "acme.core = { version = \"^1.0.0\", source = \"S\" }";
        const string Others = "acme.a = { version = \"^1.0.0\", source = \"S\" }\nacme.b = { version = \"^1.0.0\", source = \"S\" }";

        var graph = await BuildAsync(coreFirst ? $"{Core}\n{Others}" : $"{Others}\n{Core}");

        Assert.Equal(("1.5.0", "1.0.0"), (Version(graph, "acme.core"), Version(graph, "acme.a")));
        Assert.Equal([new VelaAdjustedPackage("acme.a", "1.0.0", "acme.b", "1.0.0")], graph.Adjusted);
    }

    [Theory]
    [InlineData("acme.b", "acme.core = \"^2.0.0\"")]
    [InlineData("aaa.b", "acme.core = \"^2.0.0\"")]
    [InlineData("acme.b", "acme.lost = \"^1.0.0\"")]
    [InlineData("aaa.b", "acme.lost = \"^1.0.0\"")]
    [InlineData("acme.b", "acme.core = { path = \"core\" }")]
    [InlineData("acme.b", "acme.core = { version = \"^1.0.0\", source = \"https://other.example/v3/index.json\" }")]
    [InlineData("acme.b", "acme.local = \"^2.0.0\"")]
    public async Task AVersionThatAnotherPackageExcludesCausesNoError(string excluding, string impossible)
    {
        // The newest acme.a cannot be in this graph. Whether that is known before or after the visit of what it needs changes nothing.
        Publish("acme.core", "1.5.0");
        Publish("acme.core", "2.0.0");
        _available["acme.lost"] = [];
        Publish("acme.a", "1.0.0", "acme.core = \"^1.0.0\"");
        Publish("acme.a", "1.1.0", impossible);
        Publish(excluding, "1.0.0", "acme.a = \"1.0.0\"");
        WritePackage(Path.Combine(_root, "local"), "acme.local", "1.0.0", "source-library");

        var graph = await BuildAsync(
            $"acme.local = {{ path = \"../local\" }}\nacme.core = {{ version = \"^1.0.0\", source = \"{Source}\" }}\n"
            + $"acme.a = {{ version = \"^1.0.0\", source = \"{Source}\" }}\n{excluding} = {{ version = \"^1.0.0\", source = \"{Source}\" }}");

        Assert.Equal(("1.5.0", "1.0.0"), (Version(graph, "acme.core"), Version(graph, "acme.a")));
        Assert.Equal([new VelaAdjustedPackage("acme.a", "1.0.0", excluding, "1.0.0")], graph.Adjusted);
        Assert.DoesNotContain(_requests, static request => request.Source == Other);
    }

    [Fact]
    public async Task APackageThatEndsAsALocalPathHasNoChosenVersion()
    {
        // acme.beta refuses acme.core 1.5.0 while acme.a 1.1.0 is there. Without it, acme.core is the one of the library.
        Array.ForEach(["1.2.0", "1.5.0"], version => Publish("acme.core", version));
        Publish("acme.a", "1.0.0");
        Publish("acme.a", "1.1.0", "acme.core = \"^1.0.0\"");
        Publish("acme.beta", "1.0.0", "acme.core = \"~1.2.0\"");
        Publish("acme.zeta", "1.0.0", "acme.a = \"1.0.0\"");
        WritePackage(Path.Combine(_root, "core"), "acme.core", "1.2.9", "source-library");
        WritePackage(Path.Combine(_root, "lib"), "acme.alib", "1.0.0", "source-library", "acme.core = { path = \"../core\" }");

        var graph = await BuildAsync(
            "acme.a = { version = \"^1.0.0\", source = \"S\" }\nacme.alib = { path = \"../lib\" }\n"
            + "acme.beta = { version = \"^1.0.0\", source = \"S\" }\nacme.zeta = { version = \"^1.0.0\", source = \"S\" }");

        Assert.Equal(("1.2.9", "1.0.0"), (Version(graph, "acme.core"), Version(graph, "acme.a")));
        Assert.Equal([new VelaAdjustedPackage("acme.a", "1.0.0", "acme.zeta", "1.0.0")], graph.Adjusted);
    }

    [Theory]
    [InlineData("1.3.0")]
    [InlineData("1.3.0 || 9.0.0")]
    public async Task ThePackageThatNamesAWithdrawnVersionIsNamed(string range)
    {
        Publish("acme.core", "1.2.0");
        Publish("acme.core", "1.3.0");
        Publish("acme.beta", "1.0.0", $"acme.core = \"{range}\"");
        _withdrawn.Add("acme.core 1.3.0");

        var graph = await BuildAsync("acme.core = { version = \"^1.0.0\", source = \"S\" }\nacme.beta = { version = \"^1.0.0\", source = \"S\" }");

        Assert.Equal([new VelaAdjustedPackage("acme.core", "1.3.0", "acme.beta", range)], graph.Adjusted);
    }

    [Theory]
    [InlineData("1.1.0")]
    [InlineData("1.1.0 || 3.0.0")]
    public async Task AWithdrawnVersionDoesNotStayWhenNobodyNamesIt(string range)
    {
        // acme.a 1.1.0 names acme.core 1.1.0, but acme.b excludes that acme.a. Nothing else is accepted by acme.c.
        Publish("acme.core", "1.1.0");
        Publish("acme.core", "1.2.0");
        Publish("acme.a", "1.0.0");
        Publish("acme.a", "1.1.0", $"acme.core = \"{range}\"");
        Publish("acme.b", "1.0.0", "acme.a = \"1.0.0\"");
        Publish("acme.c", "1.0.0", "acme.core = \"<1.2.0\"");
        _withdrawn.Add("acme.core 1.1.0");

        var failure = await Assert.ThrowsAsync<VelaPackageException>(() => BuildAsync(
            "acme.core = { version = \"^1.0.0\", source = \"S\" }\nacme.a = { version = \"^1.0.0\", source = \"S\" }\n"
            + "acme.b = { version = \"^1.0.0\", source = \"S\" }\nacme.c = { version = \"^1.0.0\", source = \"S\" }"));

        Assert.StartsWith("'acme.c' needs 'acme.core' <1.2.0, but 'demo' selected version 1.2.0. ", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AWithdrawnVersionThatOnlyAnExcludedPackageNamesGivesWayToAnotherGraph()
    {
        // acme.b 2.0.0 names the withdrawn acme.a 1.2.0, which excludes that acme.b. The graph without both is the only right one.
        Publish("acme.a", "1.2.0", "acme.b = \"1.4.0\"");
        Publish("acme.a", "1.3.0");
        Publish("acme.b", "1.4.0");
        Publish("acme.b", "2.0.0", "acme.a = \"1.2.0\"");
        _withdrawn.Add("acme.a 1.2.0");

        var graph = await BuildAsync("acme.a = { version = \"^1.0.0\", source = \"S\" }\nacme.b = { version = \">=1.0.0\", source = \"S\" }");

        Assert.Equal(("1.3.0", "1.4.0"), (Version(graph, "acme.a"), Version(graph, "acme.b")));
    }

    [Fact]
    public async Task AWithdrawnVersionThatExcludesWhoeverNamesItIsAnError()
    {
        // Only acme.a names acme.core 1.0.0, and only acme.core 2.0.0 needs acme.a.
        Publish("acme.core", "1.0.0");
        Publish("acme.core", "2.0.0", "acme.a = \"1.0.0\"");
        Publish("acme.a", "1.0.0", "acme.core = \"1.0.0\"");
        _withdrawn.Add("acme.core 1.0.0");

        var failure = await Assert.ThrowsAsync<VelaPackageException>(() => BuildAsync("acme.core = { version = \"*\", source = \"S\" }"));

        Assert.StartsWith("'acme.a' needs 'acme.core' 1.0.0, but 'demo' selected version 2.0.0. No version is accepted by all. ", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALockedWithdrawnVersionStays()
    {
        Publish("acme.core", "1.2.0");
        Publish("acme.core", "1.3.0");
        _withdrawn.Add("acme.core 1.3.0");

        var graph = await BuildAsync("acme.core = { version = \"^1.0.0\", source = \"S\" }", Locked("acme.core", "1.3.0", "^1.0.0") with { Source = "S" });

        Assert.Equal("1.3.0", Version(graph, "acme.core"));
    }

    [Fact]
    public async Task ThePackageThatHoldsTheLastNewerVersionBackIsNamed()
    {
        Array.ForEach(["1.2.0", "1.4.0", "1.5.0"], version => Publish("acme.core", version));
        Publish("acme.alpha", "1.0.0", "acme.core = \"<1.5.0\"");
        Publish("acme.beta", "1.0.0", "acme.core = \"~1.2.0\"");

        var graph = await BuildAsync(
            "acme.core = { version = \"^1.0.0\", source = \"S\" }\nacme.alpha = { version = \"^1.0.0\", source = \"S\" }\nacme.beta = { version = \"^1.0.0\", source = \"S\" }");

        Assert.Equal([new VelaAdjustedPackage("acme.core", "1.2.0", "acme.beta", "~1.2.0")], graph.Adjusted);
    }

    [Fact]
    public async Task ACompleteGraphStaysWhenALaterAttemptHasNoVersion()
    {
        // Without the range of acme.a 1.1.0, acme.core is 1.5.0 again, which needs a package that nobody published.
        Publish("acme.core", "1.2.0");
        Publish("acme.core", "1.5.0", "acme.lost = \"^1.0.0\"");
        _available["acme.lost"] = [];
        Publish("acme.a", "1.0.0");
        Publish("acme.a", "1.1.0", "acme.core = \"~1.2.0\"");
        Publish("acme.b", "1.0.0", "acme.a = \"1.0.0\"");

        var graph = await BuildAsync(
            "acme.core = { version = \"^1.0.0\", source = \"S\" }\nacme.a = { version = \"^1.0.0\", source = \"S\" }\nacme.b = { version = \"^1.0.0\", source = \"S\" }");

        Assert.Equal(("1.2.0", "1.0.0"), (Version(graph, "acme.core"), Version(graph, "acme.a")));
    }

    [Fact]
    public async Task ARegistryThatFailsIsNotAConflict()
    {
        Publish("acme.core", "1.2.0");
        Publish("acme.core", "1.5.0");
        Publish("acme.beta", "1.0.0", "acme.core = \"~1.2.0\"");
        var application = WriteApplication("acme.core = { version = \"^1.0.0\", source = \"S\" }\nacme.beta = { version = \"^1.0.0\", source = \"S\" }");

        var failure = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => new VelaPackageGraphBuilder(
            new Dictionary<string, VelaPackageLockPackage>(),
            (request, _) => Locate(request) is var located && located.Directory.EndsWith("1.2.0", StringComparison.Ordinal)
                ? throw new VelaRegistryRestoreException("The registry failed with HTTP 503.")
                : ValueTask.FromResult(located)).BuildAsync(application).AsTask());

        Assert.Equal("The registry failed with HTTP 503.", failure.Message);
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
                            // Something that takes a moment to end, such as a file that is being written.
                            await Task.Delay(100, CancellationToken.None);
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
        var found = _available[request.Name].Where(IsAccepted).MaxBy(static path => SemVer.Parse(Path.GetFileName(path)))
            ?? throw new VelaRegistryRestoreException($"No version of '{request.Name}' satisfies {request.Wanted}.") { HasNoVersion = true };
        return new VelaLocatedPackage(found, ArchiveSha256: null, IsWithdrawn(found) && request.LockedVersion is null);

        bool IsWithdrawn(string path) => _withdrawn.Contains($"{request.Name} {Path.GetFileName(path)}");

        bool IsAccepted(string path) => SemVer.Parse(Path.GetFileName(path)) is var version && request.Wanted.Accept(version)
            && (!IsWithdrawn(path) || request.Wanted.NameExactly(version));
    }

    private static string Version(VelaPackageGraph graph, string name) => graph.Packages.Single(package => package.Name == name).Version;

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
