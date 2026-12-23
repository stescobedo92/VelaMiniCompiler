using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Vela.Packages.Tuf;

namespace Vela.Packages.Tests;

/// <summary>A P-256 signing key with a TUF key id.</summary>
internal sealed class TufTestKey : IDisposable
{
    private TufTestKey(string keyId, ECDsa privateKey)
    {
        KeyId = keyId;
        PrivateKey = privateKey;
        PublicKeyBase64 = Convert.ToBase64String(privateKey.ExportSubjectPublicKeyInfo());
    }

    public string KeyId { get; }

    public ECDsa PrivateKey { get; }

    public string PublicKeyBase64 { get; }

    public static TufTestKey Create(string keyId) => new(keyId, ECDsa.Create(ECCurve.NamedCurves.nistP256));

    public void Dispose() => PrivateKey.Dispose();
}

internal static class TufTestSigner
{
    public const string TestKeyId = "dogfood-test-key";

    public static (ECDsa PrivateKey, string PublicKeyBase64) CreateTestKey()
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicKey = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        return (key, publicKey);
    }

    public static (string RootJson, string TargetsJson) SignTargets(
        ECDsa privateKey,
        string publicKeyBase64,
        IReadOnlyDictionary<string, TufTargetFile> targets,
        DateTimeOffset? expires = null)
    {
        var rootSigned = RootSigned(1, [(TestKeyId, publicKeyBase64)], [TestKeyId], 1, [TestKeyId], 1, expires);
        var targetsSigned = TargetsSigned(1, targets, expires);
        return (SignEnvelope(rootSigned, [(TestKeyId, privateKey)]), SignEnvelope(targetsSigned, [(TestKeyId, privateKey)]));
    }

    /// <summary>Signs a root delegating both roles (threshold 1) to the given keys.</summary>
    public static string SignRoot(
        int version,
        IReadOnlyList<TufTestKey> rootKeys,
        IReadOnlyList<TufTestKey> targetsKeys,
        IReadOnlyList<TufTestKey> signers,
        DateTimeOffset? expires = null)
    {
        var keys = rootKeys.Concat(targetsKeys)
            .DistinctBy(static key => key.KeyId)
            .Select(static key => (key.KeyId, key.PublicKeyBase64))
            .ToArray();
        var signed = RootSigned(
            version,
            keys,
            rootKeys.Select(static key => key.KeyId).ToArray(),
            1,
            targetsKeys.Select(static key => key.KeyId).ToArray(),
            1,
            expires);
        return SignEnvelope(signed, signers.Select(static key => (key.KeyId, key.PrivateKey)).ToArray());
    }

    public static string SignTargetsMetadata(
        int version,
        IReadOnlyDictionary<string, TufTargetFile> targets,
        IReadOnlyList<TufTestKey> signers,
        DateTimeOffset? expires = null) =>
        SignEnvelope(
            TargetsSigned(version, targets, expires),
            signers.Select(static key => (key.KeyId, key.PrivateKey)).ToArray());

    public static Dictionary<string, object?> RootSigned(
        int version,
        IReadOnlyList<(string KeyId, string PublicKey)> keys,
        IReadOnlyList<string> rootKeyIds,
        int rootThreshold,
        IReadOnlyList<string> targetsKeyIds,
        int targetsThreshold,
        DateTimeOffset? expires = null) =>
        new()
        {
            ["_type"] = "root",
            ["spec_version"] = "1.0",
            ["version"] = version,
            ["expires"] = FormatExpiry(expires),
            ["keys"] = keys.ToDictionary(
                static key => key.KeyId,
                static key => (object?)new Dictionary<string, object?>
                {
                    ["keytype"] = "ecdsa-sha2-nistp256",
                    ["keyval"] = new Dictionary<string, object?> { ["public"] = key.PublicKey },
                    ["scheme"] = "ecdsa-sha2-nistp256"
                }),
            ["roles"] = new Dictionary<string, object?>
            {
                ["root"] = new Dictionary<string, object?> { ["keyids"] = rootKeyIds, ["threshold"] = rootThreshold },
                ["targets"] = new Dictionary<string, object?> { ["keyids"] = targetsKeyIds, ["threshold"] = targetsThreshold }
            }
        };

    public static Dictionary<string, object?> TargetsSigned(
        int version,
        IReadOnlyDictionary<string, TufTargetFile> targets,
        DateTimeOffset? expires = null) =>
        new()
        {
            ["_type"] = "targets",
            ["spec_version"] = "1.0",
            ["version"] = version,
            ["expires"] = FormatExpiry(expires),
            ["targets"] = targets.ToDictionary(
                static pair => pair.Key,
                static pair => (object?)new Dictionary<string, object?>
                {
                    ["custom"] = new Dictionary<string, object?> { ["unlisted"] = pair.Value.IsUnlisted },
                    ["length"] = pair.Value.Length,
                    ["hashes"] = new Dictionary<string, object?> { ["sha256"] = pair.Value.Hashes.Sha256 }
                })
        };

    public static string SignEnvelope(Dictionary<string, object?> signed, IReadOnlyList<(string KeyId, ECDsa PrivateKey)> signers)
    {
        var signedJson = JsonSerializer.Serialize(signed);
        var envelopeBytes = Encoding.UTF8.GetBytes($"{{\"signed\":{signedJson}}}");
        var canonical = TufCanonicalJson.EncodeSignedPortion(envelopeBytes);
        var envelope = new Dictionary<string, object?>
        {
            ["signed"] = signed,
            ["signatures"] = signers
                .Select(signer => new Dictionary<string, object?>
                {
                    ["keyid"] = signer.KeyId,
                    ["sig"] = Convert.ToBase64String(signer.PrivateKey.SignData(canonical, HashAlgorithmName.SHA256))
                })
                .ToArray()
        };

        return JsonSerializer.Serialize(envelope);
    }

    private static string FormatExpiry(DateTimeOffset? expires) =>
        (expires ?? DateTimeOffset.UtcNow.AddYears(10)).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}
