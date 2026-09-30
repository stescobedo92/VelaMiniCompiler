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
