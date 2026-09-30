using System.Text.Json;
using Vela.Packages.Tuf;
using Xunit;

namespace Vela.Packages.Tests;

public sealed class TufVerifierTests
{
    [Fact]
    public void VerifyTargets_AcceptsSignedMetadata()
    {
        var (privateKey, publicKey) = TufTestSigner.CreateTestKey();
        var archivePath = WriteTempFile("archive.bin", [1, 2, 3, 4]);
        var targetPath = TufVerifier.BuildArchiveTargetPath("acme.demo", "1.0.0");
        var digest = TufVerifier.ComputeSha256Hex(archivePath);
        var targets = new Dictionary<string, TufTargetFile>
        {
            [targetPath] = new(new FileInfo(archivePath).Length, new TufTargetHashes(digest))
        };

        var (rootJson, targetsJson) = TufTestSigner.SignTargets(privateKey, publicKey, targets);
        var verified = TufVerifier.VerifyTargets(rootJson, targetsJson);

        Assert.True(verified.ContainsKey(targetPath));
        TufVerifier.VerifyArchive(archivePath, verified[targetPath]);
        privateKey.Dispose();
    }

    [Fact]
    public void VerifyTargets_RejectsTamperedHash()
    {
        var (privateKey, publicKey) = TufTestSigner.CreateTestKey();
        var archivePath = WriteTempFile("archive.bin", [9, 8, 7]);
        var targetPath = TufVerifier.BuildArchiveTargetPath("acme.demo", "2.0.0");
        var targets = new Dictionary<string, TufTargetFile>
        {
            [targetPath] = new(new FileInfo(archivePath).Length, new TufTargetHashes("deadbeef"))
        };

        var (rootJson, targetsJson) = TufTestSigner.SignTargets(privateKey, publicKey, targets);
        var verified = TufVerifier.VerifyTargets(rootJson, targetsJson);

        Assert.Throws<TufVerificationException>(() => TufVerifier.VerifyArchive(archivePath, verified[targetPath]));
        privateKey.Dispose();
    }

    [Fact]
    public void VerifyTargets_IgnoresUnsignedCaseVariantSignedMember()
    {
        var (privateKey, publicKey) = TufTestSigner.CreateTestKey();
        var targetPath = TufVerifier.BuildArchiveTargetPath("acme.demo", "1.0.0");
        var signedDigest = new string('a', 64);
        var targets = new Dictionary<string, TufTargetFile>
        {
            [targetPath] = new(4, new TufTargetHashes(signedDigest))
        };

        var (rootJson, targetsJson) = TufTestSigner.SignTargets(privateKey, publicKey, targets);
        var forgedJson = AppendMember(targetsJson, "Signed", ForgedTargetsSigned(targetPath));
        var verified = TufVerifier.VerifyTargets(rootJson, forgedJson);

        Assert.Equal(signedDigest, verified[targetPath].Hashes.Sha256);
        Assert.Equal(4, verified[targetPath].Length);
        privateKey.Dispose();
    }

    [Fact]
    public void VerifyTargets_RejectsDuplicateSignedMember()
    {
        var (privateKey, publicKey) = TufTestSigner.CreateTestKey();
        var targetPath = TufVerifier.BuildArchiveTargetPath("acme.demo", "1.0.0");
        var targets = new Dictionary<string, TufTargetFile>
        {
            [targetPath] = new(4, new TufTargetHashes(new string('a', 64)))
        };

        var (rootJson, targetsJson) = TufTestSigner.SignTargets(privateKey, publicKey, targets);
        var forgedJson = AppendMember(targetsJson, "signed", ForgedTargetsSigned(targetPath));

        // Rejected while parsing, before any signature is evaluated.
        var error = Assert.Throws<TufVerificationException>(() => TufVerifier.VerifyTargets(rootJson, forgedJson));
        Assert.IsType<JsonException>(error.InnerException, exactMatch: false);
        privateKey.Dispose();
    }

    [Fact]
    public void VerifyTargets_RejectsNonAsciiTargetRewrittenToAscii()
    {
        var (privateKey, publicKey) = TufTestSigner.CreateTestKey();
        var targets = new Dictionary<string, TufTargetFile>
        {
            ["acmeįdemo/1.0.0/package.vlpkg"] = new(4, new TufTargetHashes(new string('a', 64)))
        };

        // The signer's serializer escapes U+012F as į; U+012F and '/' used to share one canonical byte.
        var (rootJson, targetsJson) = TufTestSigner.SignTargets(privateKey, publicKey, targets);
        Assert.Contains("\\u012F", targetsJson, StringComparison.Ordinal);
        var forgedJson = targetsJson.Replace("\\u012F", "/", StringComparison.Ordinal);

        Assert.Throws<TufVerificationException>(() => TufVerifier.VerifyTargets(rootJson, forgedJson));
        privateKey.Dispose();
    }

    [Fact]
    public void UpdateRoot_AcceptsRotationSignedByTrustedAndNewKeys()
    {
        using var keyA = TufTestKey.Create("key-a");
        using var keyB = TufTestKey.Create("key-b");
        var trusted = TufVerifier.LoadTrustedRoot(TufTestSigner.SignRoot(1, [keyA], [keyA], [keyA]));

        var rotated = TufVerifier.UpdateRoot(trusted, TufTestSigner.SignRoot(2, [keyB], [keyB], [keyA, keyB]));

        Assert.Equal(2, rotated.Version);
        Assert.False(rotated.HasSameRole(trusted, TufVerifier.TargetsRole));
    }

    [Fact]
    public void UpdateRoot_RejectsRotationWithoutTrustedKeySignatures()
    {
        using var keyA = TufTestKey.Create("key-a");
        using var keyB = TufTestKey.Create("key-b");
        var trusted = TufVerifier.LoadTrustedRoot(TufTestSigner.SignRoot(1, [keyA], [keyA], [keyA]));

        var error = Assert.Throws<TufVerificationException>(
            () => TufVerifier.UpdateRoot(trusted, TufTestSigner.SignRoot(2, [keyB], [keyB], [keyB])));
        Assert.Contains("trusted root", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UpdateRoot_RejectsRotationNotSignedByItsOwnKeys()
    {
        using var keyA = TufTestKey.Create("key-a");
        using var keyB = TufTestKey.Create("key-b");
        var trusted = TufVerifier.LoadTrustedRoot(TufTestSigner.SignRoot(1, [keyA], [keyA], [keyA]));

        var error = Assert.Throws<TufVerificationException>(
            () => TufVerifier.UpdateRoot(trusted, TufTestSigner.SignRoot(2, [keyB], [keyB], [keyA])));
        Assert.Contains("its own root keys", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UpdateRoot_RejectsOlderOrDifferentSameVersionRoot()
    {
        using var keyA = TufTestKey.Create("key-a");
        var trusted = TufVerifier.LoadTrustedRoot(TufTestSigner.SignRoot(3, [keyA], [keyA], [keyA]));

        Assert.Contains(
            "rollback",
            Assert.Throws<TufVerificationException>(() => TufVerifier.UpdateRoot(trusted, TufTestSigner.SignRoot(2, [keyA], [keyA], [keyA]))).Message,
            StringComparison.Ordinal);
        Assert.Contains(
            "differs",
            Assert.Throws<TufVerificationException>(
                () => TufVerifier.UpdateRoot(trusted, TufTestSigner.SignRoot(3, [keyA], [keyA], [keyA], DateTimeOffset.UtcNow.AddYears(5)))).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void UpdateRoot_RejectsExpiredRootEvenWhenItIsTheTrustedOne()
    {
        using var keyA = TufTestKey.Create("key-a");
        var expiredRoot = TufTestSigner.SignRoot(1, [keyA], [keyA], [keyA], DateTimeOffset.UtcNow.AddDays(-1));
        var trusted = TufVerifier.LoadTrustedRoot(expiredRoot);

        Assert.Throws<TufVerificationException>(() => TufVerifier.UpdateRoot(trusted, expiredRoot));
    }

    [Fact]
    public void VerifyTargets_RejectsRollbackAndExpiry()
    {
        using var keyA = TufTestKey.Create("key-a");
        var root = TufVerifier.LoadTrustedRoot(TufTestSigner.SignRoot(1, [keyA], [keyA], [keyA]));
        var targets = new Dictionary<string, TufTargetFile>
        {
            [TufVerifier.BuildArchiveTargetPath("acme.demo", "1.0.0")] = new(4, new TufTargetHashes(new string('a', 64)))
        };

        Assert.Equal(7, TufVerifier.VerifyTargets(root, TufTestSigner.SignTargetsMetadata(7, targets, [keyA]), minimumVersion: 7).Version);
        Assert.Throws<TufVerificationException>(
            () => TufVerifier.VerifyTargets(root, TufTestSigner.SignTargetsMetadata(6, targets, [keyA]), minimumVersion: 7));
        Assert.Throws<TufVerificationException>(
            () => TufVerifier.VerifyTargets(root, TufTestSigner.SignTargetsMetadata(8, targets, [keyA], DateTimeOffset.UtcNow.AddMinutes(-1)), minimumVersion: 7));
    }

    [Fact]
    public void LoadTrustedRoot_CountsDistinctKeysTowardTheThreshold()
    {
        using var key = TufTestKey.Create("key-a");

        // One key listed under two ids must not satisfy a threshold of two.
        var signed = TufTestSigner.RootSigned(
            1,
            [("key-a", key.PublicKeyBase64), ("key-a-again", key.PublicKeyBase64)],
            ["key-a", "key-a-again"],
            2,
            ["key-a"],
            1);
        var rootJson = TufTestSigner.SignEnvelope(signed, [("key-a", key.PrivateKey), ("key-a-again", key.PrivateKey)]);

        Assert.Throws<TufVerificationException>(() => TufVerifier.LoadTrustedRoot(rootJson));
    }

    [Fact]
    public void LoadTrustedRoot_RejectsMissingVersion()
    {
        using var key = TufTestKey.Create("key-a");
        var signed = TufTestSigner.RootSigned(1, [("key-a", key.PublicKeyBase64)], ["key-a"], 1, ["key-a"], 1);
        signed.Remove("version");

        var error = Assert.Throws<TufVerificationException>(
            () => TufVerifier.LoadTrustedRoot(TufTestSigner.SignEnvelope(signed, [("key-a", key.PrivateKey)])));
        Assert.Contains("version", error.Message, StringComparison.Ordinal);
    }

    private static string ForgedTargetsSigned(string targetPath) =>
        "{\"_type\":\"targets\",\"version\":1,\"expires\":\"2099-01-01T00:00:00Z\",\"targets\":{"
        + $"\"{targetPath}\":{{\"length\":3,\"hashes\":{{\"sha256\":\"{new string('b', 64)}\"}}}}}}}}";

    private static string AppendMember(string envelopeJson, string name, string valueJson) =>
        $"{envelopeJson[..envelopeJson.LastIndexOf('}')]},\"{name}\":{valueJson}}}";

    private static string WriteTempFile(string name, byte[] content)
    {
        var path = Path.Combine(Path.GetTempPath(), "vela-packages-tests", Guid.NewGuid().ToString("N"), name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }
}
