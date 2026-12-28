using System.Net;
using System.Text;
using Vela.Backend;
using Vela.Packages;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Restores of a whole project with the real client. The registry is a handler that answers from memory.</summary>
public sealed class PackageRestorerTests : IDisposable
{
    private const string Registry = "https://registry.example/";
    private readonly string _root = Directory.CreateTempSubdirectory("vela-restorer-").FullName;
    private readonly Dictionary<string, byte[]> _answers = new(StringComparer.Ordinal);

    [Fact]
    public async Task EightPackagesAreDownloadedAtTheSameTimeAndNoMore()
    {
        var names = Enumerable.Range(10, 20).Select(static number => $"acme.p{number}").ToArray();
        Array.ForEach(names, name => Publish(name, "1.0.0"));
        var (inFlight, most) = (0, 0);
        var enough = new TaskCompletionSource();
        using var client = CreateClient(async uri =>
        {
            if (!uri.EndsWith(VelaDependencyArchive.Extension, StringComparison.Ordinal))
            {
                return;
            }

            var now = Interlocked.Increment(ref inFlight);
            InterlockedMax(ref most, now);
            if (now == 8)
            {
                // Time for a ninth one that should not come.
                await Task.Delay(200);
                enough.TrySetResult();
            }

            await enough.Task.WaitAsync(TimeSpan.FromSeconds(30));
            Interlocked.Decrement(ref inFlight);
        });

        var graph = await VelaPackageRestorer.RestoreAsync(
            WriteApplication(string.Join('\n', names.Select(static name => $"{name} = {{ version = \"^1.0.0\", source = \"{Registry}\" }}"))), client);

        Assert.Equal(8, most);
        Assert.Equal([.. names, "demo"], graph.BuildOrder.Select(static package => package.Name));
        Assert.All(graph.Packages, static package => Assert.True(File.Exists(package.ManifestPath)));
    }

    [Fact]
    public async Task APackageThatNobodyPublishedStopsTheRestore()
    {
        Publish("acme.a", "1.0.0");
        using var client = CreateClient();

        var failure = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => VelaPackageRestorer.RestoreAsync(
            WriteApplication($"acme.a = {{ version = \"^1.0.0\", source = \"{Registry}\" }}\nacme.lost = {{ version = \"^1.0.0\", source = \"{Registry}\" }}"), client));

        Assert.Contains("acme.lost", failure.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_root, "demo", "vela.lock")));
    }

    [Theory]
    [InlineData("file", "^1.0.0", "acme.b")]
    [InlineData("file", "^1.0.0", "aaa.b")]
    [InlineData("http", "^1.0.0", "acme.b")]
    [InlineData("http", "1.0.0", "acme.b")]
    public async Task APackageThatOnlyAnExcludedVersionNeedsMayNotExist(string kind, string range, string excluding)
    {
        // acme.a 1.1.0 needs a package that the registry does not have, but another package only accepts acme.a 1.0.0.
        var registry = kind == "file" ? new Uri(Path.Combine(_root, "registry") + Path.DirectorySeparatorChar).AbsoluteUri : Registry;
        Publish("acme.a", "1.0.0");
        Publish("acme.a", "1.1.0", $"acme.lost = \"{range}\"");
        Publish(excluding, "1.0.0", "acme.a = \"1.0.0\"");
        _answers[$"{Registry}packages/acme.a/index.json"] = "{\"versions\":[\"1.0.0\",\"1.1.0\"]}"u8.ToArray();
        _answers[$"{Registry}packages/acme.a/1.0.0/manifest.json"] = "{}"u8.ToArray();
        var application = WriteApplication(
            $"acme.a = {{ version = \"^1.0.0\", source = \"{registry}\" }}\n{excluding} = {{ version = \"^1.0.0\", source = \"{registry}\" }}");
        using var client = CreateClient();

        var graph = await VelaPackageRestorer.RestoreAsync(application, client);

        Assert.Equal("1.0.0", graph.Packages.Single(static package => package.Name == "acme.a").Version);
    }

    [Fact]
    public async Task AnOfflineRestoreLooksInTheCacheOfTheClient()
    {
        Publish("acme.a", "1.0.0");
        var application = WriteApplication($"acme.a = {{ version = \"^1.0.0\", source = \"{Registry}\" }}");
        using var client = CreateClient();
        await VelaPackageRestorer.RestoreAsync(application, client);
        File.Delete(Path.Combine(application, "vela.lock"));

        // The copy is there, and it is not signed. A build without the environment variable would not take it either.
        var failure = await Assert.ThrowsAsync<VelaPackageException>(() => VelaPackageRestorer.RestoreAsync(application, client, offline: true));

        Assert.Contains("is cached, but that copy was not verified", failure.Message, StringComparison.Ordinal);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static void InterlockedMax(ref int target, int value)
    {
        for (var current = Volatile.Read(ref target); current < value;)
        {
            var seen = Interlocked.CompareExchange(ref target, value, current);
            if (seen == current)
            {
                return;
            }

            current = seen;
        }
    }

    private VelaRestoreClient CreateClient(Func<string, Task>? before = null) => new(
        new VelaPackageCache(Path.Combine(_root, "cache")),
        new VelaRestoreOptions { AllowUnsignedHttp = true, AllowUnsignedFile = true, ReuseVerifiedMetadata = true, TrustStoreDirectory = Path.Combine(_root, "trust") },
        new Answers(_answers, before));

    private void Publish(string name, string version, string dependencies = "")
    {
        var source = Path.Combine(_root, "source", name);
        Directory.CreateDirectory(Path.Combine(source, "src"));
        File.WriteAllText(Path.Combine(source, "vela.toml"), $"[package]\nname = \"{name}\"\nversion = \"{version}\"\nkind = \"source-library\"\n\n[dependencies]\n{dependencies}\n");
        File.WriteAllText(Path.Combine(source, "src", "lib.vela"), "pub fn value() -> Int { return 1; }");
        _answers[$"{Registry}packages/{name}/index.json"] = Encoding.UTF8.GetBytes($"{{\"versions\":[\"{version}\"]}}");
        var archive = Path.Combine(_root, "registry", name, version, $"package{VelaDependencyArchive.Extension}");
        _answers[$"{Registry}packages/{name}/{version}/package.vlpkg"] = File.ReadAllBytes(VelaDependencyArchive.Pack(source, archive));
    }

    private string WriteApplication(string dependencies)
    {
        var application = Path.Combine(_root, "demo");
        Directory.CreateDirectory(Path.Combine(application, "src"));
        File.WriteAllText(Path.Combine(application, "vela.toml"), $"[package]\nname = \"demo\"\nversion = \"0.1.0\"\nkind = \"application\"\n\n[dependencies]\n{dependencies}\n");
        File.WriteAllText(Path.Combine(application, "src", "main.vela"), "fn main() -> Void { }");
        return application;
    }

    private sealed class Answers(IReadOnlyDictionary<string, byte[]> answers, Func<string, Task>? before) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!.AbsoluteUri;
            await (before?.Invoke(uri) ?? Task.CompletedTask);
            return answers.TryGetValue(uri, out var body)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) }
                : new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }
}
