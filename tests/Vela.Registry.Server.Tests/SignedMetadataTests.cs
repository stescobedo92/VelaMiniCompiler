using System.IO.Compression;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Vela.Packages.Tuf;
using Xunit;

namespace Vela.Registry.Server.Tests;

public sealed class SignedMetadataTests
{
    [Fact]
    public async Task ConcurrentPushesOfDifferentPackagesKeepTheMetadataValid()
    {
        await using var registry = await RegistryFixture.CreateAsync(("MaxConcurrentUploads", "16"), ("MaxUploadsPerClient", "16"));
        using var ana = await registry.SignUpAsync("ana");
        var key = await ana.CreateKeyAsync();
        await registry.PublishAsync(key, "acme.first");
        using var done = new CancellationTokenSource();
        var observed = Task.Run(async () =>
        {
            // Whatever a client sees while packages are published has to verify, with a version that never decreases.
            long last = 0;
            while (!done.IsCancellationRequested)
            {
                await registry.VerifiedTargetsAsync();
                var version = (await registry.GetJsonAsync("v3/tuf/targets.json")).GetProperty("signed").GetProperty("version").GetInt64();
                Assert.True(version >= last);
                last = version;
            }
        });
        await Task.WhenAll(Enumerable.Range(0, 16).Select(index => registry.PublishAsync(key, "acme.p" + (index % 8), index < 8 ? "1.0.0" : "1.1.0-rc." + index)));
        await done.CancelAsync();
        await observed;

        var targets = await registry.VerifiedTargetsAsync();
        Assert.Equal(17, targets.Count);
        foreach (var (path, target) in targets)
        {
            var bytes = await registry.Client.GetByteArrayAsync("v3/packages/" + path);
            Assert.Equal(target.Length, bytes.Length);
            Assert.Equal(target.Hashes.Sha256, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)));
        }
    }

    [Fact]
    public async Task TwoServersOnOneDatabaseServeTheSameMetadata()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        var key = await ana.CreateKeyAsync();
        await registry.PublishAsync(key, "acme.demo");
        Assert.False((await registry.VerifiedTargetsAsync())[TestArchive.Target("acme.demo", "1.0.0")].IsUnlisted);

        // An administration command is another process that signs through the same database.
        await using (var command = registry.CreateCommandServices())
        {
            await command.GetRequiredService<PackageManager>()
                .SetListedAsync(new Caller(1, "ana", false, null), "acme.demo", "1.0.0", new ListingRequest(false), CancellationToken.None);
        }

        Assert.True((await registry.VerifiedTargetsAsync())[TestArchive.Target("acme.demo", "1.0.0")].IsUnlisted);
    }

    [Fact]
    public async Task UnlistingSignsTheFlagAndRelistingRemovesIt()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        var key = await ana.CreateKeyAsync();
        await registry.PublishAsync(key, "acme.demo", "1.0.0");
        await registry.PublishAsync(key, "acme.demo", "1.1.0");
        await Browser.SucceedAsync(ana.PutAsync("api/v1/packages/acme.demo/1.1.0/listing", new { listed = false }));

        var targets = await registry.VerifiedTargetsAsync();
        Assert.True(targets[TestArchive.Target("acme.demo", "1.1.0")].IsUnlisted);
        Assert.False(targets[TestArchive.Target("acme.demo", "1.0.0")].IsUnlisted);
        Assert.Equal("1.0.0", (await registry.GetJsonAsync("api/v1/packages/acme.demo")).GetProperty("version").GetString());
        Assert.Equal(["1.0.0"], (await registry.GetJsonAsync("v3/packages/acme.demo/index.json")).GetProperty("versions").EnumerateArray().Select(static item => item.GetString()));
        using (var exact = await registry.Client.GetAsync("v3/packages/acme.demo/1.1.0/package.vlpkg"))
        {
            Assert.Equal(HttpStatusCode.OK, exact.StatusCode);
        }

        await Browser.SucceedAsync(ana.PutAsync("api/v1/packages/acme.demo/1.1.0/listing", new { listed = true }));
        Assert.False((await registry.VerifiedTargetsAsync())[TestArchive.Target("acme.demo", "1.1.0")].IsUnlisted);
    }

    [Fact]
    public async Task TargetsAreSignedAgainWellBeforeTheyExpire()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        var publisher = registry.Services.GetRequiredService<TargetsPublisher>();
        var first = publisher.Current();
        registry.Clock.Advance(TimeSpan.FromDays(6));
        Assert.False(await publisher.RenewIfNeededAsync(CancellationToken.None));
        registry.Clock.Advance(TimeSpan.FromDays(2));
        Assert.True(await publisher.RenewIfNeededAsync(CancellationToken.None));
        var second = publisher.Current();
        Assert.True(second.Version > first.Version);
        Assert.True(second.Expires > first.Expires.AddDays(7));
    }

    [Fact]
    public async Task ARestartSignsExpiredTargetsBeforeServingThem()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        registry.Clock.Advance(TimeSpan.FromDays(30));
        await registry.RestartAsync();
        var expires = (await registry.GetJsonAsync("v3/tuf/targets.json")).GetProperty("signed").GetProperty("expires").GetDateTimeOffset();
        Assert.True(expires > registry.Clock.GetUtcNow().AddDays(13));
    }

    [Fact]
    public async Task VersionsKeepIncreasingAfterAnOldBackupIsRestored()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        var key = await ana.CreateKeyAsync();
        var backup = Path.Combine(registry.Root, "backup");
        await RegistryCommands.BackupAsync(registry.DataPath, backup, TextWriter.Null);
        await registry.PublishAsync(key, "acme.demo");
        var seen = registry.Services.GetRequiredService<TargetsPublisher>().Current().Version;

        await registry.StopAsync();
        Directory.Delete(registry.DataPath, recursive: true);
        Directory.Move(backup, registry.DataPath);
        registry.Clock.Advance(TimeSpan.FromHours(1));
        await registry.StartAsync();
        Assert.True(registry.Services.GetRequiredService<TargetsPublisher>().Current().Version > seen);
        await registry.PublishAsync(key, "acme.demo");
        Assert.True(registry.Services.GetRequiredService<TargetsPublisher>().Current().Version > seen);
    }

    [Fact]
    public async Task RenewedRootIsServedAsAChainAndANewTargetsKeySignsAgain()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        var trust = Path.Combine(registry.Root, "trust");
        var first = TufVerifier.LoadTrustedRoot(await registry.Client.GetStringAsync("v3/tuf/root.json"));
        await registry.StopAsync();
        RegistryTrustCommands.Renew(trust, newRootKey: false, newTargetsKey: true, registry.Clock, TextWriter.Null);
        // The operator may keep only the newest root in the keys directory: the server remembers the public ones.
        File.Delete(Path.Combine(registry.KeysPath, "1.root.json"));
        await registry.StartAsync();

        var rotated = TufVerifier.RotateRoot(first, TufVerifier.ParseRoot(await registry.Client.GetStringAsync("v3/tuf/2.root.json")));
        Assert.Equal(2, rotated.Version);
        Assert.Equal(rotated.Fingerprint, (await registry.GetJsonAsync("api/v1/site")).GetProperty("tufRootFingerprint").GetString());
        using (var old = await registry.Client.GetAsync("v3/tuf/1.root.json"))
        {
            Assert.Equal(HttpStatusCode.OK, old.StatusCode);
        }

        await registry.StartAndPublishOneAsync();
        Assert.Single(await registry.VerifiedTargetsAsync());
    }

    [Fact]
    public async Task ANewRootKeyIsTrustedThroughTheOldOneAndReplacesIt()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        var trust = Path.Combine(registry.Root, "trust");
        var offline = Path.Combine(trust, "offline", "root.key.pem");
        var first = TufVerifier.LoadTrustedRoot(await registry.Client.GetStringAsync("v3/tuf/root.json"));
        var oldKey = await File.ReadAllTextAsync(offline);
        await registry.StopAsync();
        var output = new StringWriter();
        RegistryTrustCommands.Renew(trust, newRootKey: true, newTargetsKey: false, registry.Clock, output);
        Assert.Contains("is the new root key", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(oldKey, await File.ReadAllTextAsync(offline + ".old"));
        var newKey = await File.ReadAllTextAsync(offline);
        Assert.NotEqual(oldKey, newKey);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(offline));
        }

        // The old key cannot sign another root, and the new one can.
        await File.WriteAllTextAsync(offline, oldKey);
        Assert.Throws<InvalidOperationException>(() => RegistryTrustCommands.Renew(trust, newRootKey: false, newTargetsKey: false, registry.Clock, TextWriter.Null));
        await File.WriteAllTextAsync(offline, newKey);
        RegistryTrustCommands.Renew(trust, newRootKey: false, newTargetsKey: false, registry.Clock, TextWriter.Null);

        // A client that knows only the first root follows the chain.
        await registry.StartAsync();
        var second = TufVerifier.RotateRoot(first, TufVerifier.ParseRoot(await registry.Client.GetStringAsync("v3/tuf/2.root.json")));
        var third = TufVerifier.RotateRoot(second, TufVerifier.ParseRoot(await registry.Client.GetStringAsync("v3/tuf/3.root.json")));
        Assert.Equal(3, third.Version);
        await registry.StartAndPublishOneAsync();
        Assert.Single(await registry.VerifiedTargetsAsync());
    }

    [Fact]
    public async Task ServerRefusesToStartWithoutUsableKeys()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        await registry.StopAsync();
        var key = Path.Combine(registry.KeysPath, "targets.key.pem");
        var original = await File.ReadAllTextAsync(key);

        File.Delete(key);
        await Assert.ThrowsAsync<InvalidOperationException>(registry.StartAsync);
        await File.WriteAllTextAsync(key, "not a key");
        await Assert.ThrowsAsync<InvalidOperationException>(registry.StartAsync);
        using (var other = TufSigningKey.Create())
        {
            File.Delete(key);
            other.Save(key);
        }

        await Assert.ThrowsAsync<InvalidOperationException>(registry.StartAsync);
        await File.WriteAllTextAsync(key, original);
        registry.Clock.Advance(TimeSpan.FromDays(366));
        await Assert.ThrowsAsync<InvalidOperationException>(registry.StartAsync);
        registry.Clock.Advance(TimeSpan.FromDays(-366));
        await registry.StartAsync();
    }

    [Fact]
    public async Task MetadataUsesRevalidationAndNumberedRootsAreImmutable()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var targets = await registry.Client.GetAsync("v3/tuf/targets.json");
        Assert.True(targets.Headers.CacheControl!.NoCache);
        using var request = new HttpRequestMessage(HttpMethod.Get, "v3/tuf/targets.json");
        request.Headers.IfNoneMatch.Add(targets.Headers.ETag!);
        using var unchanged = await registry.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode);
        using var root = await registry.Client.GetAsync("v3/tuf/1.root.json");
        Assert.Contains("immutable", root.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("gzip, br", true)]
    [InlineData("br", false)]
    [InlineData("gzip;q=0", false)]
    public async Task TargetsAreCompressedOnlyForClientsThatAcceptIt(string accepted, bool compressed)
    {
        await using var registry = await RegistryFixture.CreateAsync();
        await registry.StartAndPublishOneAsync();
        var plain = await registry.Client.GetByteArrayAsync("v3/tuf/targets.json");
        using var request = new HttpRequestMessage(HttpMethod.Get, "v3/tuf/targets.json");
        request.Headers.TryAddWithoutValidation("Accept-Encoding", accepted);
        using var response = await registry.Client.SendAsync(request);

        Assert.Equal(compressed ? ["gzip"] : [], response.Content.Headers.ContentEncoding);
        Assert.Contains("Accept-Encoding", response.Headers.Vary);
        Assert.Equal(compressed, response.Headers.ETag!.Tag.EndsWith("-gzip\"", StringComparison.Ordinal));
        await using var body = await response.Content.ReadAsStreamAsync();
        await using var decoded = compressed ? new GZipStream(body, CompressionMode.Decompress) : body;
        using var content = new MemoryStream();
        await decoded.CopyToAsync(content);
        Assert.Equal(plain, content.ToArray());

        using var again = new HttpRequestMessage(HttpMethod.Get, "v3/tuf/targets.json");
        again.Headers.TryAddWithoutValidation("Accept-Encoding", accepted);
        again.Headers.IfNoneMatch.Add(response.Headers.ETag!);
        using var unchanged = await registry.Client.SendAsync(again);
        Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode);
    }

    [Fact]
    public void InitTrustSeparatesTheRootKeyAndNeverReplacesATrustRoot()
    {
        var directory = Directory.CreateTempSubdirectory("vela-trust-").FullName;
        try
        {
            var output = new StringWriter();
            RegistryTrustCommands.Initialize(directory, TimeProvider.System, output);
            Assert.Equal(["root.key.pem"], Directory.GetFiles(Path.Combine(directory, "offline")).Select(Path.GetFileName));
            Assert.Equal(["1.root.json", "targets.key.pem"], Directory.GetFiles(Path.Combine(directory, "keys")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
            Assert.DoesNotContain("PRIVATE KEY", output.ToString(), StringComparison.Ordinal);
            Assert.Throws<InvalidOperationException>(() => RegistryTrustCommands.Initialize(directory, TimeProvider.System, output));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

internal static class RegistryFixtureExtensions
{
    public static async Task StartAndPublishOneAsync(this RegistryFixture registry)
    {
        using var ana = await registry.SignUpAsync("ana");
        await registry.PublishAsync(await ana.CreateKeyAsync(), "acme.demo");
    }
}
