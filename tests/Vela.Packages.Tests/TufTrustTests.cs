using System.Text;
using System.Text.Json;
using Vela.Packages.Tuf;
using Xunit;

namespace Vela.Packages.Tests;

public sealed class TufTrustTests : IDisposable
{
    private const string PackageName = "acme.demo";
    private const string HttpBase = "https://registry.example/vela/";

    private readonly string _root = TestRegistry.CreateTempDirectory();
    private readonly TufTestKey _keyA = TufTestKey.Create("key-a");
    private readonly TufTestKey _keyB = TufTestKey.Create("key-b");
    private readonly Dictionary<string, TufTargetFile> _targets = new(StringComparer.Ordinal);

    private string RegistryRoot => Path.Combine(_root, "registry");

    private string RegistryUrl => new Uri(RegistryRoot).AbsoluteUri;

    private string TrustDirectory => Path.Combine(_root, "trust");

    public void Dispose()
    {
        _keyA.Dispose();
        _keyB.Dispose();
        TestRegistry.DeleteDirectory(_root);
    }

    [Fact]
    public async Task FirstVerifiedRestore_PinsRoot_AndLaterTamperedRootIsRejected()
    {
        Publish("1.0.0");
        WriteMetadata(RootSignedBy(1, _keyA), targetsVersion: 1, _keyA);
        await RestoreAsync("1.0.0");

        var record = Assert.Single(Directory.GetFiles(TrustDirectory, "*.json"));
        Assert.Contains("\"rootVersion\": 1", await File.ReadAllTextAsync(record), StringComparison.Ordinal);

        // Whoever controls the registry now swaps in their own self-signed root, first at the same version...
        Publish("1.1.0");
        WriteMetadata(RootSignedBy(1, _keyB), targetsVersion: 2, _keyB);
        var sameVersion = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => RestoreAsync("1.1.0"));
        Assert.Contains("differs from the trusted root", sameVersion.Message, StringComparison.Ordinal);
        Assert.Contains(record, sameVersion.Message, StringComparison.Ordinal);

        // ...then as a "newer" root that the pinned key never signed.
        WriteMetadata(RootSignedBy(2, _keyB), targetsVersion: 2, _keyB);
        var newerVersion = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => RestoreAsync("1.1.0"));
        Assert.Contains("threshold of the trusted root", newerVersion.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PinnedFileRegistry_RequiresMetadata_AndRejectsUnarchivedVersions()
    {
        Publish("1.0.0");
        WriteMetadata(RootSignedBy(1, _keyA), targetsVersion: 1, _keyA);
        await RestoreAsync("1.0.0");

        Publish("1.1.0");
        Directory.Delete(Path.Combine(RegistryRoot, "tuf"), recursive: true);
        var missing = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => RestoreAsync("1.1.0"));
        Assert.Contains("requires TUF verification", missing.Message, StringComparison.Ordinal);

        // Metadata is verified before any version directory is looked at, so an unarchived version fails on it too.
        WriteUnarchivedVersion("1.2.0");
        var unarchived = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => RestoreAsync("1.2.0"));
        Assert.Contains("requires TUF verification", unarchived.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FileRegistryWithTufDirectory_RejectsUnarchivedVersionEvenBeforePinning()
    {
        Publish("1.0.0");
        WriteMetadata(RootSignedBy(1, _keyA), targetsVersion: 1, _keyA);
        WriteUnarchivedVersion("2.0.0");

        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => RestoreAsync("2.0.0"));
        Assert.Contains("tuf directory", error.Message, StringComparison.Ordinal);
        Assert.Contains("do not list are ignored", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RootRotation_SignedByPinnedKeys_IsAccepted_AndOldRootIsThenRejected()
    {
        Publish("1.0.0");
        var rootV1 = RootSignedBy(1, _keyA);
        WriteMetadata(rootV1, targetsVersion: 1, _keyA);
        await RestoreAsync("1.0.0");

        // Version 2 hands both roles to key B and is signed by the pinned key A as well as by B itself.
        Publish("1.1.0");
        WriteMetadata(TufTestSigner.SignRoot(2, [_keyB], [_keyB], [_keyA, _keyB]), targetsVersion: 2, _keyB);
        var restored = await RestoreAsync("1.1.0");
        Assert.Equal("1.1.0", restored.Version);
        Assert.Contains("\"rootVersion\": 2", await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(TrustDirectory))), StringComparison.Ordinal);

        // Serving the superseded root again is a rollback, even though it is validly signed.
        Publish("1.2.0");
        WriteMetadata(rootV1, targetsVersion: 3, _keyA);
        var rollback = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => RestoreAsync("1.2.0"));
        Assert.Contains("older than the trusted version 2", rollback.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RootRotation_NotSignedByPinnedKeys_IsRejected()
    {
        Publish("1.0.0");
        WriteMetadata(RootSignedBy(1, _keyA), targetsVersion: 1, _keyA);
        await RestoreAsync("1.0.0");

        Publish("1.1.0");
        WriteMetadata(TufTestSigner.SignRoot(2, [_keyB], [_keyB], [_keyB]), targetsVersion: 2, _keyB);
        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => RestoreAsync("1.1.0"));
        Assert.Contains("threshold of the trusted root (version 1)", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConsecutiveRootRotations_AreFollowedThroughVersionedRoots()
    {
        using var keyC = TufTestKey.Create("key-c");
        Publish("1.0.0");
        WriteMetadata(RootSignedBy(1, _keyA), targetsVersion: 1, _keyA);
        await RestoreAsync("1.0.0");

        // Two rotations since the pin (A -> B -> C): version 3 on its own is not signed by the pinned key A...
        var rootV2 = TufTestSigner.SignRoot(2, [_keyB], [_keyB], [_keyA, _keyB]);
        var rootV3 = TufTestSigner.SignRoot(3, [keyC], [keyC], [_keyB, keyC]);
        Publish("1.1.0");
        WriteMetadata(rootV3, targetsVersion: 2, keyC);
        var unchained = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => RestoreAsync("1.1.0"));
        Assert.Contains("threshold of the trusted root (version 1)", unchained.Message, StringComparison.Ordinal);

        // ...but each step of the published chain 1 -> 2 -> 3 is signed by the root before it.
        TestRegistry.WriteVersionedRoot(RegistryRoot, 2, rootV2);
        TestRegistry.WriteVersionedRoot(RegistryRoot, 3, rootV3);
        Assert.Equal("1.1.0", (await RestoreAsync("1.1.0")).Version);
        Assert.Contains("\"rootVersion\": 3", await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(TrustDirectory))), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RootRotationChain_WithAnUnauthorizedStepInTheMiddle_IsRejected()
    {
        using var keyC = TufTestKey.Create("key-c");
        Publish("1.0.0");
        WriteMetadata(RootSignedBy(1, _keyA), targetsVersion: 1, _keyA);
        await RestoreAsync("1.0.0");

        // Version 2 is signed only by its own new key B, not by the pinned key A; version 3 chains correctly from 2.
        var rootV3 = TufTestSigner.SignRoot(3, [keyC], [keyC], [_keyB, keyC]);
        TestRegistry.WriteVersionedRoot(RegistryRoot, 2, TufTestSigner.SignRoot(2, [_keyB], [_keyB], [_keyB]));
        TestRegistry.WriteVersionedRoot(RegistryRoot, 3, rootV3);
        Publish("1.1.0");
        WriteMetadata(rootV3, targetsVersion: 2, keyC);

        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => RestoreAsync("1.1.0"));
        Assert.Contains("threshold of the trusted root (version 1)", error.Message, StringComparison.Ordinal);
        Assert.Contains("\"rootVersion\": 1", await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(TrustDirectory))), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task RootRotationChain_RejectsVersionGapsAndRepeats(int heldVersion)
    {
        Publish("1.0.0");
        WriteMetadata(RootSignedBy(1, _keyA), targetsVersion: 1, _keyA);
        await RestoreAsync("1.0.0");

        // "2.root.json" must hold version 2, even though the pinned key A signed it.
        TestRegistry.WriteVersionedRoot(RegistryRoot, 2, RootSignedBy(heldVersion, _keyA));
        Publish("1.1.0");
        WriteMetadata(RootSignedBy(3, _keyA), targetsVersion: 2, _keyA);

        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => RestoreAsync("1.1.0"));
        Assert.Contains($"published as version 2 holds version {heldVersion}", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RootRotationChain_IsBoundedByMaxRootRotations()
    {
        Publish("1.0.0");
        WriteMetadata(RootSignedBy(1, _keyA), targetsVersion: 1, _keyA);
        await RestoreAsync("1.0.0");

        // Every version is published and validly signed, but the latest is one step beyond the cap.
        var latestVersion = TufVerifier.MaxRootRotations + 2;
        var roots = new string[latestVersion + 1];
        for (var version = 2; version <= latestVersion; version++)
        {
            roots[version] = RootSignedBy(version, _keyA);
            TestRegistry.WriteVersionedRoot(RegistryRoot, version, roots[version]);
        }

        Publish("1.1.0");
        WriteMetadata(roots[latestVersion], targetsVersion: 2, _keyA);
        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => RestoreAsync("1.1.0"));
        Assert.Contains($"more than {TufVerifier.MaxRootRotations} versions ahead", error.Message, StringComparison.Ordinal);

        // Exactly the cap is still walked.
        File.Delete(Path.Combine(RegistryRoot, "tuf", $"{latestVersion}.root.json"));
        WriteMetadata(roots[latestVersion - 1], targetsVersion: 2, _keyA);
        Assert.Equal("1.1.0", (await RestoreAsync("1.1.0")).Version);
    }

    [Fact]
    public async Task HttpRootRotation_RequestsVersionedRootsOnlyUpToTheLatestRoot()
    {
        using var keyC = TufTestKey.Create("key-c");
        var cache = new VelaPackageCache(Path.Combine(_root, "cache"));
        var first = TestRegistry.PackPackage(_root, PackageName, "1.0.0");
        _targets[TufVerifier.BuildArchiveTargetPath(PackageName, "1.0.0")] = TestRegistry.TargetFor(first);
        var pinning = HttpPackageResponses("1.0.0", first);
        pinning[$"{HttpBase}tuf/root.json"] = Encoding.UTF8.GetBytes(RootSignedBy(1, _keyA));
        pinning[$"{HttpBase}tuf/targets.json"] = Encoding.UTF8.GetBytes(TufTestSigner.SignTargetsMetadata(1, _targets, [_keyA]));
        var pinningHandler = new FakeRegistryHandler(pinning);
        using (var client = new VelaRestoreClient(cache, TestRegistry.Options(_root), pinningHandler))
        {
            await client.RestoreAsync(PackageName, "1.0.0", HttpBase);
        }

        // Without a rotation, restores make no extra request for versioned roots.
        Assert.DoesNotContain($"{HttpBase}tuf/2.root.json", pinningHandler.RequestedUris);

        var second = TestRegistry.PackPackage(_root, PackageName, "1.1.0");
        _targets[TufVerifier.BuildArchiveTargetPath(PackageName, "1.1.0")] = TestRegistry.TargetFor(second);
        var rootV3 = TufTestSigner.SignRoot(3, [keyC], [keyC], [_keyB, keyC]);
        var rotated = HttpPackageResponses("1.1.0", second);
        rotated[$"{HttpBase}tuf/2.root.json"] = Encoding.UTF8.GetBytes(TufTestSigner.SignRoot(2, [_keyB], [_keyB], [_keyA, _keyB]));
        rotated[$"{HttpBase}tuf/3.root.json"] = Encoding.UTF8.GetBytes(rootV3);
        rotated[$"{HttpBase}tuf/root.json"] = Encoding.UTF8.GetBytes(rootV3);
        rotated[$"{HttpBase}tuf/targets.json"] = Encoding.UTF8.GetBytes(TufTestSigner.SignTargetsMetadata(2, _targets, [keyC]));
        var handler = new FakeRegistryHandler(rotated);
        using var later = new VelaRestoreClient(cache, TestRegistry.Options(_root), handler);

        Assert.Equal("1.1.0", (await later.RestoreAsync(PackageName, "1.1.0", HttpBase)).Version);
        Assert.Contains($"{HttpBase}tuf/2.root.json", handler.RequestedUris);
        Assert.Contains($"{HttpBase}tuf/3.root.json", handler.RequestedUris);
        Assert.DoesNotContain($"{HttpBase}tuf/4.root.json", handler.RequestedUris);
    }

    [Fact]
    public async Task TargetsRollback_IsRejected()
    {
        Publish("1.0.0");
        var root = RootSignedBy(1, _keyA);
        WriteMetadata(root, targetsVersion: 3, _keyA);
        await RestoreAsync("1.0.0");

        Publish("1.1.0");
        WriteMetadata(root, targetsVersion: 2, _keyA);
        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => RestoreAsync("1.1.0"));
        Assert.Contains("targets metadata version 2 is older than the previously seen version 3", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TargetsKeyRotation_ResetsTargetsVersionBaseline()
    {
        Publish("1.0.0");
        WriteMetadata(RootSignedBy(1, _keyA), targetsVersion: 5, _keyA);
        await RestoreAsync("1.0.0");

        // The registry recovers from a targets-key compromise: new targets key B, numbering restarts at 1.
        Publish("1.1.0");
        WriteMetadata(TufTestSigner.SignRoot(2, [_keyA], [_keyB], [_keyA]), targetsVersion: 1, _keyB);
        var restored = await RestoreAsync("1.1.0");
        Assert.Equal("1.1.0", restored.Version);

        // With key A again, version 1 is a new document of other keys, and not a replacement of the last one.
        Publish("1.2.0");
        WriteMetadata(TufTestSigner.SignRoot(3, [_keyA], [_keyA], [_keyA]), targetsVersion: 1, _keyA);
        Assert.Equal("1.2.0", (await RestoreAsync("1.2.0")).Version);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ANewerRootCountsEvenWhenItsTargetsFail(bool targetsArrive)
    {
        Publish("1.0.0");
        var rootV1 = RootSignedBy(1, _keyA);
        WriteMetadata(rootV1, targetsVersion: 1, _keyA);
        await RestoreAsync("1.0.0");

        // Root 2 retires key A, and the targets that come with it are not signed yet by key B, or do not arrive.
        WriteMetadata(TufTestSigner.SignRoot(2, [_keyB], [_keyB], [_keyA, _keyB]), targetsVersion: 2, _keyA);
        if (!targetsArrive)
        {
            File.Delete(Path.Combine(RegistryRoot, "tuf", "targets.json"));
        }

        await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => RestoreAsync("1.0.0"));

        // Whoever has the retired key cannot go back to the root that trusted it.
        Publish("1.1.0");
        WriteMetadata(rootV1, targetsVersion: 3, _keyA);
        var rollback = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => RestoreAsync("1.1.0"));
        Assert.Contains("older than the trusted version 2", rollback.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ANewerRootOverHttpCountsEvenWhenItsTargetsAreMissing()
    {
        var archive = TestRegistry.PackPackage(_root, PackageName, "1.0.0");
        _targets[TufVerifier.BuildArchiveTargetPath(PackageName, "1.0.0")] = TestRegistry.TargetFor(archive);
        var rootV1 = RootSignedBy(1, _keyA);
        var responses = HttpPackageResponses("1.0.0", archive);
        ServeMetadata(rootV1, targetsVersion: 1, _keyA);
        await RestoreOverHttpAsync();

        ServeMetadata(TufTestSigner.SignRoot(2, [_keyB], [_keyB], [_keyA, _keyB]), targetsVersion: 2, _keyB);
        responses.Remove($"{HttpBase}tuf/targets.json");
        await Assert.ThrowsAsync<VelaRegistryRestoreException>(RestoreOverHttpAsync);

        ServeMetadata(rootV1, targetsVersion: 3, _keyA);
        var rollback = await Assert.ThrowsAsync<VelaRegistryRestoreException>(RestoreOverHttpAsync);
        Assert.Contains("older than the trusted version 2", rollback.Message, StringComparison.Ordinal);

        async Task RestoreOverHttpAsync()
        {
            using var client = new VelaRestoreClient(
                new VelaPackageCache(Path.Combine(_root, "cache")), TestRegistry.Options(_root), new FakeRegistryHandler(responses));
            await client.RestoreAsync(PackageName, "1.0.0", HttpBase);
        }

        void ServeMetadata(string root, int targetsVersion, TufTestKey signer)
        {
            responses[$"{HttpBase}tuf/root.json"] = Encoding.UTF8.GetBytes(root);
            responses[$"{HttpBase}tuf/targets.json"] = Encoding.UTF8.GetBytes(TufTestSigner.SignTargetsMetadata(targetsVersion, _targets, [signer]));
        }
    }

    [Fact]
    public async Task ABusyTrustRecordIsExplained()
    {
        var store = new TufTrustStore(TrustDirectory) { LockTimeout = TimeSpan.FromMilliseconds(100) };
        await using var held = await store.AcquireLockAsync(HttpBase, CancellationToken.None);

        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => store.AcquireLockAsync(HttpBase, CancellationToken.None));

        Assert.Contains($"The trust of registry '{HttpBase}' is still in use", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExpiredTargets_AreRejected()
    {
        Publish("1.0.0");
        TestRegistry.WriteTuf(
            RegistryRoot,
            RootSignedBy(1, _keyA),
            TufTestSigner.SignTargetsMetadata(1, _targets, [_keyA], DateTimeOffset.UtcNow.AddDays(-1)));

        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => RestoreAsync("1.0.0"));
        Assert.Contains("expired", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExplicitRoot_TakesPrecedenceOverTheRegistryRootOnFirstUse()
    {
        var explicitRootPath = Path.Combine(_root, "trusted-root.json");
        await File.WriteAllTextAsync(explicitRootPath, RootSignedBy(1, _keyA));
        var options = TestRegistry.Options(_root, trustedRootPath: explicitRootPath);

        Publish("1.0.0");
        WriteMetadata(RootSignedBy(1, _keyB), targetsVersion: 1, _keyB);
        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => RestoreAsync("1.0.0", options));
        Assert.Contains(VelaRestoreOptions.TrustedRootVariable, error.Message, StringComparison.Ordinal);
        Assert.Contains("\"rootVersion\": 1", await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(TrustDirectory, "*.json"))), StringComparison.Ordinal);

        WriteMetadata(await File.ReadAllTextAsync(explicitRootPath), targetsVersion: 1, _keyA);
        Assert.Equal("1.0.0", (await RestoreAsync("1.0.0", options)).Version);
    }

    [Fact]
    public async Task ExplicitRoot_RequiresMetadataFromEverySource()
    {
        var explicitRootPath = Path.Combine(_root, "trusted-root.json");
        await File.WriteAllTextAsync(explicitRootPath, RootSignedBy(1, _keyA));
        WriteUnarchivedVersion("1.0.0");

        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(
            () => RestoreAsync("1.0.0", TestRegistry.Options(_root, trustedRootPath: explicitRootPath)));
        Assert.Contains("requires TUF verification", error.Message, StringComparison.Ordinal);
        Assert.Contains(VelaRestoreOptions.TrustedRootVariable, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HttpRegistryWithoutTuf_FailsClosed_UnlessUnsignedIsAllowed()
    {
        var archive = TestRegistry.PackPackage(_root, PackageName, "1.0.0");
        var responses = HttpPackageResponses("1.0.0", archive);

        using (var strict = new VelaRestoreClient(new VelaPackageCache(Path.Combine(_root, "cache-strict")), TestRegistry.Options(_root), new FakeRegistryHandler(responses)))
        {
            var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => strict.RestoreAsync(PackageName, "1.0.0", HttpBase));
            Assert.Contains("requires TUF verification", error.Message, StringComparison.Ordinal);
            Assert.Contains(VelaRestoreOptions.AllowUnsignedVariable, error.Message, StringComparison.Ordinal);
        }

        using var lenient = new VelaRestoreClient(
            new VelaPackageCache(Path.Combine(_root, "cache-lenient")),
            TestRegistry.Options(_root, allowUnsignedHttp: true),
            new FakeRegistryHandler(responses));
        Assert.Equal("1.0.0", (await lenient.RestoreAsync(PackageName, "1.0.0", HttpBase)).Version);
        Assert.False(Directory.Exists(TrustDirectory) && Directory.GetFiles(TrustDirectory, "*.json").Length > 0);
    }

    [Fact]
    public async Task PinnedHttpRegistry_RequiresMetadata_EvenWhenUnsignedIsAllowed()
    {
        var options = TestRegistry.Options(_root, allowUnsignedHttp: true);
        var first = TestRegistry.PackPackage(_root, PackageName, "1.0.0");
        _targets[TufVerifier.BuildArchiveTargetPath(PackageName, "1.0.0")] = TestRegistry.TargetFor(first);
        var signed = HttpPackageResponses("1.0.0", first);
        signed[$"{HttpBase}tuf/root.json"] = Encoding.UTF8.GetBytes(RootSignedBy(1, _keyA));
        signed[$"{HttpBase}tuf/targets.json"] = Encoding.UTF8.GetBytes(TufTestSigner.SignTargetsMetadata(1, _targets, [_keyA]));
        using (var client = new VelaRestoreClient(new VelaPackageCache(Path.Combine(_root, "cache")), options, new FakeRegistryHandler(signed)))
        {
            await client.RestoreAsync(PackageName, "1.0.0", HttpBase);
        }

        Assert.Single(Directory.GetFiles(TrustDirectory, "*.json"));
        var unsigned = HttpPackageResponses("1.1.0", TestRegistry.PackPackage(_root, PackageName, "1.1.0"));
        using var later = new VelaRestoreClient(new VelaPackageCache(Path.Combine(_root, "cache")), options, new FakeRegistryHandler(unsigned));
        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => later.RestoreAsync(PackageName, "1.1.0", HttpBase));
        Assert.Contains("its root is pinned", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnErrorOfTheMetadataIsNotAnUnsignedRegistry()
    {
        var responses = HttpPackageResponses("1.0.0", TestRegistry.PackPackage(_root, PackageName, "1.0.0"));
        using var client = new VelaRestoreClient(
            new VelaPackageCache(Path.Combine(_root, "cache")),
            TestRegistry.Options(_root, allowUnsignedHttp: true),
            new FakeRegistryHandler(responses) { MissingStatus = System.Net.HttpStatusCode.BadGateway });

        var error = await Assert.ThrowsAsync<VelaRegistryRestoreException>(() => client.RestoreAsync(PackageName, "1.0.0", HttpBase));

        // The user already allows unsigned registries, so the message does not ask for it.
        Assert.Contains("it is not known whether it is signed", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(VelaRestoreOptions.AllowUnsignedVariable, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnverifiedCachedCopy_IsNotServedForASourceThatRequiresTuf()
    {
        var cache = new VelaPackageCache(Path.Combine(_root, "cache"));

        // A development registry without TUF puts an unverified 1.0.0 into the shared cache.
        var devRegistry = Path.Combine(_root, "dev-registry");
        TestRegistry.Publish(devRegistry, PackageName, "1.0.0", TestRegistry.PackPackage(_root, PackageName, "1.0.0", "pub fn origin() -> str { \"dev\" }"));
        using (var devClient = new VelaRestoreClient(cache, TestRegistry.Options(_root)))
        {
            await devClient.RestoreAsync(PackageName, "1.0.0", new Uri(devRegistry).AbsoluteUri);
        }

        Assert.Null(cache.ReadVerifiedSource(PackageName, "1.0.0"));

        // The signed HTTP registry must not be satisfied by that copy.
        var signedArchive = TestRegistry.PackPackage(_root, PackageName, "1.0.0", "pub fn origin() -> str { \"signed\" }");
        _targets[TufVerifier.BuildArchiveTargetPath(PackageName, "1.0.0")] = TestRegistry.TargetFor(signedArchive);
        var responses = HttpPackageResponses("1.0.0", signedArchive);
        responses[$"{HttpBase}tuf/root.json"] = Encoding.UTF8.GetBytes(RootSignedBy(1, _keyA));
        responses[$"{HttpBase}tuf/targets.json"] = Encoding.UTF8.GetBytes(TufTestSigner.SignTargetsMetadata(1, _targets, [_keyA]));
        var handler = new FakeRegistryHandler(responses);
        using var client = new VelaRestoreClient(cache, TestRegistry.Options(_root), handler);
        var restored = await client.RestoreAsync(PackageName, "1.0.0", HttpBase);

        Assert.Contains($"{HttpBase}packages/{PackageName}/1.0.0/package.vlpkg", handler.RequestedUris);
        Assert.Contains("signed", await File.ReadAllTextAsync(Path.Combine(restored.Path, "src", "lib.vela")), StringComparison.Ordinal);
        Assert.Equal(HttpBase, cache.ForRegistry(new Uri(HttpBase)).ReadVerifiedSource(PackageName, "1.0.0"));

        // Now the verified copy is reused without another download.
        var again = await client.RestoreAsync(PackageName, "1.0.0", HttpBase);
        Assert.Equal(restored.Path, again.Path);
        Assert.Single(handler.RequestedUris, uri => uri.EndsWith("package.vlpkg", StringComparison.Ordinal));
    }

    [Fact]
    public void NormalizeSource_TreatsEquivalentSpellingsAsOneSource()
    {
        Assert.Equal(
            TufTrustStore.NormalizeSource(new Uri("https://Registry.Example:443/vela")),
            TufTrustStore.NormalizeSource(new Uri("https://registry.example/vela/?q=1#frag")));
        Assert.NotEqual(
            TufTrustStore.NormalizeSource(new Uri("https://registry.example/vela/")),
            TufTrustStore.NormalizeSource(new Uri("https://registry.example:8443/vela/")));
    }

    [Fact]
    public void TrustStore_RejectsCorruptedRecord()
    {
        var store = new TufTrustStore(TrustDirectory);
        const string Source = "https://registry.example/vela/";
        Directory.CreateDirectory(TrustDirectory);
        File.WriteAllText(store.GetRecordPath(Source), "{ not json");

        var error = Assert.Throws<TufVerificationException>(() => store.TryLoad(Source));
        Assert.Contains("corrupted", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TrustStore_IsReadWhileAnotherCommandSavesIt()
    {
        var store = new TufTrustStore(TrustDirectory);
        using var root = JsonDocument.Parse("{\"signed\":{}}");
        var record = new TufTrustRecord(RegistryUrl, "anchor", 1, 0, root.RootElement);
        store.Save(record);

        // Windows does not replace a file that is open.
        var saving = Task.Run(() =>
        {
            for (var version = 1; version <= 50; version++)
            {
                store.Save(record with { TargetsVersion = version });
            }
        });
        while (!saving.IsCompleted)
        {
            Assert.Equal("anchor", store.TryLoad(RegistryUrl)?.Anchor);
            await Task.Delay(1);
        }

        await saving;
        Assert.Equal(50, store.TryLoad(RegistryUrl)?.TargetsVersion);
    }

    [Fact]
    public void TrustStore_SaveIsReadBackAndOwnerOnlyOnUnix()
    {
        var store = new TufTrustStore(TrustDirectory);
        const string Source = "https://registry.example/vela/";
        using var document = JsonDocument.Parse(RootSignedBy(1, _keyA));
        store.Save(new TufTrustRecord(Source, "anchor", 1, 4, document.RootElement.Clone()));

        var record = store.TryLoad(Source);
        Assert.NotNull(record);
        Assert.Equal(4, record.TargetsVersion);
        Assert.Empty(Directory.GetFiles(TrustDirectory, "*.tmp"));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(store.GetRecordPath(Source)));
        }
    }

    private static string RootSignedBy(int version, TufTestKey key) => TufTestSigner.SignRoot(version, [key], [key], [key]);

    private void Publish(string version)
    {
        var archive = TestRegistry.PackPackage(_root, PackageName, version);
        TestRegistry.Publish(RegistryRoot, PackageName, version, archive);
        _targets[TufVerifier.BuildArchiveTargetPath(PackageName, version)] = TestRegistry.TargetFor(archive);
    }

    private void WriteMetadata(string rootJson, int targetsVersion, TufTestKey targetsSigner) =>
        TestRegistry.WriteTuf(RegistryRoot, rootJson, TufTestSigner.SignTargetsMetadata(targetsVersion, _targets, [targetsSigner]));

    private void WriteUnarchivedVersion(string version)
    {
        var versionDirectory = Path.Combine(RegistryRoot, PackageName, version);
        Directory.CreateDirectory(versionDirectory);
        File.WriteAllText(
            Path.Combine(versionDirectory, "vela.toml"),
            $"[package]\nname = \"{PackageName}\"\nversion = \"{version}\"\nkind = \"library\"\n");
    }

    private async Task<VelaRestoredPackage> RestoreAsync(string version, VelaRestoreOptions? options = null)
    {
        using var client = new VelaRestoreClient(new VelaPackageCache(Path.Combine(_root, "cache")), options ?? TestRegistry.Options(_root));
        return await client.RestoreAsync(PackageName, version, RegistryUrl);
    }

    private static Dictionary<string, byte[]> HttpPackageResponses(string version, string archivePath)
    {
        var manifestJson = JsonSerializer.Serialize(
            new VelaPackageManifest(PackageName, version, VelaPackageKind.SourceLibrary, new Dictionary<string, string>()),
            VelaPackageJsonContext.Default.VelaPackageManifest);
        return new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [$"{HttpBase}packages/{PackageName}/{version}/manifest.json"] = Encoding.UTF8.GetBytes(manifestJson),
            [$"{HttpBase}packages/{PackageName}/{version}/package.vlpkg"] = File.ReadAllBytes(archivePath)
        };
    }
}
