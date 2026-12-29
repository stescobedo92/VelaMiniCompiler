using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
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
    public async Task ARenewalThatCannotWriteLeavesTheKeysThatWork()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        var trust = Path.Combine(registry.Root, "trust");
        await registry.StopAsync();
        var before = Files();

        // A folder with the name of a file that a renewal writes, and with the name that it gives to the key it replaces.
        foreach (var name in new[] { "keys/2.root.json.new", "offline/root.key.pem.new", "keys/targets.key.pem.new", "offline/root.key.pem.old" })
        {
            var folder = Directory.CreateDirectory(Path.Combine(trust, name));
            Assert.ThrowsAny<Exception>(() => RegistryTrustCommands.Renew(trust, newRootKey: true, newTargetsKey: true, registry.Clock, TextWriter.Null));
            folder.Delete();
            Assert.Equal(before, Files().Where(static file => !file.Key.EndsWith(".new", StringComparison.Ordinal)));
        }

        RegistryTrustCommands.Renew(trust, newRootKey: true, newTargetsKey: true, registry.Clock, TextWriter.Null);
        Assert.Equal(
            ["1.root.json", "2.root.json", "root.key.pem", "root.key.pem.old", "targets.key.pem", "targets.key.pem.old"],
            Files().Select(static file => Path.GetFileName(file.Key)).Order(StringComparer.Ordinal));
        await registry.StartAsync();
        await registry.StartAndPublishOneAsync();
        Assert.Single(await registry.VerifiedTargetsAsync());

        KeyValuePair<string, string>[] Files() =>
            [.. Directory.GetFiles(trust, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(static file => KeyValuePair.Create(file, File.ReadAllText(file)))];
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ARenewalThatStoppedCanBeRepeated(bool newRootKey, bool newTargetsKey)
    {
        await using var registry = await RegistryFixture.CreateAsync();
        var (trust, keys) = (Path.Combine(registry.Root, "trust"), registry.KeysPath);
        await registry.StopAsync();

        // Both keys had already changed once, so there is an older one of each.
        RegistryTrustCommands.Renew(trust, newRootKey: true, newTargetsKey: true, registry.Clock, TextWriter.Null);
        var before = Files();
        RegistryTrustCommands.Renew(trust, newRootKey, newTargetsKey, registry.Clock, TextWriter.Null);
        var after = Files();

        // The names that each step gives, in their order. A renewal can stop before any of them.
        List<(string From, string To)> steps =
        [
            .. newRootKey ? Replaced("offline/root.key.pem") : [],
            .. newTargetsKey ? Replaced("keys/targets.key.pem") : [],
            ("keys/3.root.json.new", "keys/3.root.json")
        ];
        for (var done = 0; done < steps.Count; done++)
        {
            foreach (var file in Directory.GetFiles(trust, "*", SearchOption.AllDirectories))
            {
                File.Delete(file);
            }

            foreach (var (name, content) in before)
            {
                File.WriteAllText(Path.Combine(trust, name), content);
            }

            foreach (var (from, to) in steps.Where(static step => step.From.EndsWith(".new", StringComparison.Ordinal)))
            {
                File.WriteAllText(Path.Combine(trust, from), after[to]);
            }

            foreach (var (from, to) in steps.Take(done))
            {
                File.Move(Path.Combine(trust, from), Path.Combine(trust, to), overwrite: true);
            }

            RegistryTrustCommands.Renew(trust, newRootKey, newTargetsKey, registry.Clock, TextWriter.Null);
            var repeated = Files();
            Assert.Equal(after.Keys, repeated.Keys);
            Assert.Equal(newRootKey, repeated["offline/root.key.pem"] != before["offline/root.key.pem"]);
            Assert.Equal(before[newRootKey ? "offline/root.key.pem" : "offline/root.key.pem.old"], repeated["offline/root.key.pem.old"]);
            Assert.Equal(before[newTargetsKey ? "keys/targets.key.pem" : "keys/targets.key.pem.old"], repeated["keys/targets.key.pem.old"]);
        }

        await registry.StartAsync();
        await registry.StartAndPublishOneAsync();
        Assert.Single(await registry.VerifiedTargetsAsync());

        static (string From, string To)[] Replaced(string name) => [(name, name + ".old"), (name + ".new", name)];

        SortedDictionary<string, string> Files() => new(
            Directory.GetFiles(trust, "*", SearchOption.AllDirectories).ToDictionary(file => Path.GetRelativePath(trust, file).Replace('\\', '/'), File.ReadAllText),
            StringComparer.Ordinal);
    }

    [Fact]
    public async Task ARenewalNeverReplacesARootKeyThatItDoesNotKnow()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        var trust = Path.Combine(registry.Root, "trust");
        var (root, targets, second) = (Path.Combine(trust, "offline", "root.key.pem"), Path.Combine(registry.KeysPath, "targets.key.pem"), Path.Combine(registry.KeysPath, "2.root.json"));
        await registry.StopAsync();

        var firstKey = await File.ReadAllTextAsync(root);

        // Somebody moved the document to the server instead of copying it. Its root key is the only one that can sign the next one.
        Renew(newRootKey: true);
        File.Move(second, second + ".moved");
        var key = await File.ReadAllTextAsync(root);
        Assert.Contains("copy the root documents of the server", Assert.Throws<InvalidOperationException>(() => Renew()).Message, StringComparison.Ordinal);
        Assert.Equal(key, await File.ReadAllTextAsync(root));
        File.Move(second + ".moved", second);
        Assert.Contains($"Copy every N.root.json of '{registry.KeysPath}' to", Renew(), StringComparison.Ordinal);

        File.Move(root, root + ".moved");
        Assert.Contains("'root.key.pem.old' or the key of your backup in its place", Assert.Throws<InvalidOperationException>(() => Renew()).Message, StringComparison.Ordinal);
        File.Move(root + ".moved", root);

        // The key of the targets can be only on the server.
        File.Delete(targets);
        var missing = Assert.Throws<InvalidOperationException>(() => Renew()).Message;
        Assert.Contains("Copy from the server the root documents", missing, StringComparison.Ordinal);
        Assert.Contains("--new-targets-key", missing, StringComparison.Ordinal);
        Assert.Contains($"Copy every N.root.json and targets.key.pem of '{registry.KeysPath}' to", Renew(newTargetsKey: true), StringComparison.Ordinal);

        await registry.StartAsync();

        // What an older renewal left, and the only copy of a later root key: it stays where it is.
        Renew(newRootKey: true);
        key = await File.ReadAllTextAsync(root);
        await File.WriteAllBytesAsync(second + ".new", await File.ReadAllBytesAsync(second));
        foreach (var version in new[] { 2, 3, 4, 5 })
        {
            File.Delete(Path.Combine(registry.KeysPath, $"{version}.root.json"));
        }

        await File.WriteAllTextAsync(root + ".old", firstKey);
        Assert.Throws<InvalidOperationException>(() => Renew());
        Assert.Equal(key, await File.ReadAllTextAsync(root));

        string Renew(bool newRootKey = false, bool newTargetsKey = false)
        {
            var output = new StringWriter();
            RegistryTrustCommands.Renew(trust, newRootKey, newTargetsKey, registry.Clock, output);
            return output.ToString();
        }
    }

    [Fact]
    public async Task ARenewalNeverNamesAReplacedTargetsKeyAgain()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        var trust = Path.Combine(registry.Root, "trust");
        var targets = Path.Combine(registry.KeysPath, "targets.key.pem");
        var (second, third) = (Path.Combine(registry.KeysPath, "2.root.json"), Path.Combine(registry.KeysPath, "3.root.json"));
        await registry.StopAsync();
        var stolen = await File.ReadAllTextAsync(targets);
        RegistryTrustCommands.Renew(trust, newRootKey: false, newTargetsKey: true, registry.Clock, TextWriter.Null);

        // The computer with the root key went back to an older copy, and then it got only the document of the server.
        var current = await File.ReadAllTextAsync(targets);
        await File.WriteAllTextAsync(targets, stolen);
        var refused = Assert.Throws<InvalidOperationException>(() => RegistryTrustCommands.Renew(trust, newRootKey: false, newTargetsKey: false, registry.Clock, TextWriter.Null));
        Assert.Contains("does not have the targets key that 2.root.json names", refused.Message, StringComparison.Ordinal);
        Assert.Equal(["1.root.json", "2.root.json"], Directory.GetFiles(registry.KeysPath, "*.root.json*").Select(Path.GetFileName).Order(StringComparer.Ordinal));

        await File.WriteAllTextAsync(targets, current);
        RegistryTrustCommands.Renew(trust, newRootKey: false, newTargetsKey: false, registry.Clock, TextWriter.Null);
        await registry.StartAsync();
        await registry.StopAsync();

        // The computer went back to the first root and signed a second and a third one. Only the third one is not published, and it is valid after the second.
        var published = await File.ReadAllBytesAsync(second);
        File.Delete(second);
        File.Delete(third);
        await File.WriteAllTextAsync(targets, stolen);
        RegistryTrustCommands.Renew(trust, newRootKey: false, newTargetsKey: false, registry.Clock, TextWriter.Null);
        RegistryTrustCommands.Renew(trust, newRootKey: false, newTargetsKey: false, registry.Clock, TextWriter.Null);
        await File.WriteAllBytesAsync(second, published);
        File.Delete(Path.Combine(registry.DataPath, "tuf", "3.root.json"));
        refused = Assert.Throws<InvalidOperationException>(() => RegistryTrustCommands.Renew(trust, newRootKey: false, newTargetsKey: false, registry.Clock, TextWriter.Null));
        Assert.StartsWith("3.root.json names a targets key that an earlier root replaced", refused.Message, StringComparison.Ordinal);
        Assert.Equal(refused.Message, (await Assert.ThrowsAsync<InvalidOperationException>(registry.StartAsync)).Message);

        // What the message says works.
        RegistryTrustCommands.Renew(trust, newRootKey: false, newTargetsKey: true, registry.Clock, TextWriter.Null);
        await registry.StartAsync();
    }

    [Fact]
    public async Task AServerThatPublishedAReplacedTargetsKeyStartsAndCanReplaceItAgain()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        var trust = Path.Combine(registry.Root, "trust");
        var targets = Path.Combine(registry.KeysPath, "targets.key.pem");
        await registry.StopAsync();
        var first = await File.ReadAllTextAsync(targets);
        RegistryTrustCommands.Renew(trust, newRootKey: false, newTargetsKey: true, registry.Clock, TextWriter.Null);

        // Versions up to 0.14.0 could sign and publish this root.
        await File.WriteAllTextAsync(targets, first);
        using (var root = TufSigningKey.Load(Path.Combine(trust, "offline", "root.key.pem")))
        using (var key = TufSigningKey.Load(targets))
        {
            var third = TufDocuments.SignRoot(3, registry.Clock.GetUtcNow().AddDays(300), (root.Id, root.PublicKey), (key.Id, key.PublicKey), root);
            await File.WriteAllBytesAsync(Path.Combine(registry.KeysPath, "3.root.json"), third);
            await Assert.ThrowsAsync<InvalidOperationException>(registry.StartAsync);
            await File.WriteAllBytesAsync(Path.Combine(registry.DataPath, "tuf", "3.root.json"), third);
        }

        await registry.StartAsync();
        await registry.StopAsync();
        RegistryTrustCommands.Renew(trust, newRootKey: false, newTargetsKey: true, registry.Clock, TextWriter.Null);
        await registry.StartAsync();
        await registry.StopAsync();

        // Clients know the four roots, also when the data comes back from a backup that is older than the third one.
        File.Delete(Path.Combine(registry.DataPath, "tuf", "3.root.json"));
        File.Delete(Path.Combine(registry.DataPath, "tuf", "4.root.json"));
        await registry.StartAsync();
    }

    [Fact]
    public async Task ADocumentThatIsMissingOrDamagedIsNotSignedAgain()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        var trust = Path.Combine(registry.Root, "trust");
        var second = Path.Combine(registry.KeysPath, "2.root.json");
        await registry.StopAsync();
        RegistryTrustCommands.Renew(trust, newRootKey: true, newTargetsKey: false, registry.Clock, TextWriter.Null);
        RegistryTrustCommands.Renew(trust, newRootKey: false, newTargetsKey: false, registry.Clock, TextWriter.Null);

        // The server came back from a backup that is older than both roots.
        var content = await File.ReadAllTextAsync(second);
        foreach (var damaged in new[] { null, string.Empty, content[..100], content.Replace("\"expires\":\"2", "\"expires\":\"3", StringComparison.Ordinal) })
        {
            File.Delete(second);
            if (damaged is not null)
            {
                await File.WriteAllTextAsync(second, damaged);
            }

            foreach (var message in new[]
            {
                (await Assert.ThrowsAsync<InvalidOperationException>(registry.StartAsync)).Message,
                Assert.Throws<InvalidOperationException>(() => RegistryTrustCommands.Renew(trust, newRootKey: false, newTargetsKey: false, registry.Clock, TextWriter.Null)).Message
            })
            {
                Assert.StartsWith(damaged is null ? "2.root.json is missing" : "2.root.json is not valid", message, StringComparison.Ordinal);
                Assert.Contains("Sign another one with its number only if the server has never had it", message, StringComparison.Ordinal);
            }
        }

        await File.WriteAllTextAsync(second, content);
        await registry.StartAsync();
        await registry.StopAsync();

        // Now the server has published it, and a damaged document is still not another root.
        await File.WriteAllTextAsync(second, content.Replace("\"expires\":\"2", "\"expires\":\"3", StringComparison.Ordinal));
        Assert.StartsWith("2.root.json is not valid", (await Assert.ThrowsAsync<InvalidOperationException>(registry.StartAsync)).Message, StringComparison.Ordinal);

        foreach (var root in Directory.GetFiles(registry.KeysPath, "*.root.json"))
        {
            File.Delete(root);
        }

        var none = Assert.Throws<InvalidOperationException>(() => RegistryTrustCommands.Renew(trust, newRootKey: false, newTargetsKey: false, registry.Clock, TextWriter.Null));
        Assert.Contains("Check --dir", none.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ServerRefusesAnotherRootWithTheVersionOfAPublishedOne()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        var trust = Path.Combine(registry.Root, "trust");
        var (first, second) = (Path.Combine(registry.KeysPath, "1.root.json"), Path.Combine(registry.KeysPath, "2.root.json"));
        var published = Path.Combine(registry.DataPath, "tuf", "2.root.json");
        await registry.StopAsync();
        RegistryTrustCommands.Renew(trust, newRootKey: false, newTargetsKey: false, registry.Clock, TextWriter.Null);
        await registry.StartAsync();
        var known = TufVerifier.LoadTrustedRoot(await registry.Client.GetStringAsync("v3/tuf/root.json"));
        await registry.StopAsync();

        // The computer with the root key did not have the second root, so it signed another one.
        File.Delete(second);
        registry.Clock.Advance(TimeSpan.FromDays(1));
        RegistryTrustCommands.Renew(trust, newRootKey: false, newTargetsKey: false, registry.Clock, TextWriter.Null);
        var refused = (await Assert.ThrowsAsync<InvalidOperationException>(registry.StartAsync)).Message;
        Assert.Contains("The 2.root.json of", refused, StringComparison.Ordinal);
        Assert.Equal(known.Fingerprint, TufVerifier.LoadTrustedRoot(await File.ReadAllTextAsync(published)).Fingerprint);

        // What the message says works, and clients follow the chain.
        File.Copy(published, second, overwrite: true);
        RegistryTrustCommands.Renew(trust, newRootKey: false, newTargetsKey: false, registry.Clock, TextWriter.Null);
        await registry.StartAsync();
        Assert.Equal(3, TufVerifier.RotateRoot(known, TufVerifier.ParseRoot(await registry.Client.GetStringAsync("v3/tuf/3.root.json"))).Version);
        await registry.StopAsync();

        // Clients compare the signed content, not the spaces. A damaged copy takes the content of the keys directory again.
        await File.AppendAllTextAsync(first, "\n");
        var content = await File.ReadAllTextAsync(second);
        foreach (var damaged in new[] { "{", content.Replace("\"expires\":\"2", "\"expires\":\"3", StringComparison.Ordinal), UnknownCurve(content) })
        {
            Assert.NotEqual(content, damaged);
            await File.WriteAllTextAsync(published, damaged);
            await registry.StartAsync();
            Assert.Equal(content, await File.ReadAllTextAsync(published));
            await registry.StopAsync();
        }

        // Without the root key there is only a new root, and clients trust it by hand.
        Directory.Delete(trust, recursive: true);
        RegistryTrustCommands.Initialize(trust, registry.Clock, TextWriter.Null);
        await Assert.ThrowsAsync<InvalidOperationException>(registry.StartAsync);
        Directory.Delete(Path.Combine(registry.DataPath, "tuf"), recursive: true);
        await registry.StartAsync();

        static string UnknownCurve(string root) => Regex.Replace(
            root, "\"public\":\"([^\"]+)\"", static match => $"\"public\":\"{Convert.ToBase64String(WithUnknownCurve(Convert.FromBase64String(match.Groups[1].Value)))}\"");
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
        var pem = PemEncoding.Find(original);
        await File.WriteAllTextAsync(key, PemEncoding.WriteString("PRIVATE KEY", WithUnknownCurve(Convert.FromBase64String(original[pem.Base64Data]))));
        Assert.Contains("PEM private key", (await Assert.ThrowsAsync<InvalidOperationException>(registry.StartAsync)).Message, StringComparison.Ordinal);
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

    /// <summary>Changes the last byte of the identifier of P-256 to one that no platform knows.</summary>
    private static byte[] WithUnknownCurve(byte[] key)
    {
        ReadOnlySpan<byte> curve = [0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x03, 0x01, 0x07];
        key[key.AsSpan().IndexOf(curve) + curve.Length - 1] = 0x7F;
        return key;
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
