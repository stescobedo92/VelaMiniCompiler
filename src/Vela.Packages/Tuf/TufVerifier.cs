using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Vela.Packages.Tuf;

/// <summary>Verifies simplified single-role TUF root and targets metadata.</summary>
public static class TufVerifier
{
    private const string ExpectedKeyType = "ecdsa-sha2-nistp256";

    private static readonly JsonDocumentOptions EnvelopeOptions = new() { AllowDuplicateProperties = false };

    /// <summary>Validates <paramref name="targetsJson"/> against <paramref name="rootJson"/> and returns the target map.</summary>
    public static IReadOnlyDictionary<string, TufTargetFile> VerifyTargets(string rootJson, string targetsJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootJson);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetsJson);

        using var rootDocument = ParseEnvelope(rootJson);
        using var targetsDocument = ParseEnvelope(targetsJson);

        // Only the exact "signed" element whose canonical bytes are verified is ever deserialized, so
        // unsigned sibling members (for example a case-variant "Signed") cannot reach the result.
        var rootSigned = GetSignedElement(rootDocument);
        var root = Deserialize(rootSigned, TufJsonContext.Default.TufRootSigned, "Root");
        ValidateSignedEnvelope(
            ReadSignatures(rootDocument),
            rootSigned,
            "root",
            root.Roles,
            root.Keys);

        var targetsSigned = GetSignedElement(targetsDocument);
        ValidateSignedEnvelope(
            ReadSignatures(targetsDocument),
            targetsSigned,
            "targets",
            root.Roles,
            root.Keys,
            roleName: "targets");
        var targets = Deserialize(targetsSigned, TufJsonContext.Default.TufTargetsSigned, "Targets");

        if (targets.Targets.Count == 0)
        {
            throw new TufVerificationException("Targets metadata does not contain any targets.");
        }

        return targets.Targets;
    }

    /// <summary>Computes the lowercase hex SHA-256 digest of a file.</summary>
    public static string ComputeSha256Hex(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    /// <summary>Builds the registry-relative archive path checked against targets metadata.</summary>
    public static string BuildArchiveTargetPath(string packageName, string version) =>
        $"{packageName}/{version}/package{VelaDependencyArchive.Extension}";

    /// <summary>Verifies an archive against a TUF target entry.</summary>
    public static void VerifyArchive(string archivePath, TufTargetFile target)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentNullException.ThrowIfNull(target);

        if (!File.Exists(archivePath))
        {
            throw new TufVerificationException($"Archive '{archivePath}' was not found.");
        }

        var length = new FileInfo(archivePath).Length;
        if (length != target.Length)
        {
            throw new TufVerificationException(
                $"Archive length {length} does not match TUF metadata length {target.Length}.");
        }

        var digest = ComputeSha256Hex(archivePath);
        if (!string.Equals(digest, target.Hashes.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new TufVerificationException("Archive SHA-256 does not match signed TUF targets metadata.");
        }
    }

    private static JsonDocument ParseEnvelope(string json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, EnvelopeOptions);
        }
        catch (JsonException ex)
        {
            throw new TufVerificationException("TUF metadata is not valid JSON or contains duplicate members.", ex);
        }

        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            document.Dispose();
            throw new TufVerificationException("TUF metadata must be a JSON object.");
        }

        return document;
    }

    private static JsonElement GetSignedElement(JsonDocument document) =>
        document.RootElement.TryGetProperty("signed", out var signed) && signed.ValueKind == JsonValueKind.Object
            ? signed
            : throw new TufVerificationException("TUF metadata is missing the signed portion.");

    private static IReadOnlyList<TufSignature> ReadSignatures(JsonDocument document) =>
        document.RootElement.TryGetProperty("signatures", out var signatures)
            ? Deserialize(signatures, TufJsonContext.Default.IReadOnlyListTufSignature, "Signature")
            : throw new TufVerificationException("TUF metadata is missing signatures.");

    private static T Deserialize<T>(JsonElement element, JsonTypeInfo<T> typeInfo, string description)
        where T : class
    {
        try
        {
            return element.Deserialize(typeInfo)
                ?? throw new TufVerificationException($"{description} metadata is empty.");
        }
        catch (JsonException ex)
        {
            throw new TufVerificationException($"{description} metadata is malformed.", ex);
        }
    }

    private static void ValidateSignedEnvelope(
        IReadOnlyList<TufSignature> signatures,
        JsonElement signed,
        string expectedType,
        IReadOnlyDictionary<string, TufRoleDefinition> roles,
        IReadOnlyDictionary<string, TufPublicKey> keys,
        string? roleName = null)
    {
        var type = signed.TryGetProperty("_type", out var typeElement) && typeElement.ValueKind == JsonValueKind.String
            ? typeElement.GetString()
            : null;
        if (!string.Equals(type, expectedType, StringComparison.Ordinal))
        {
            throw new TufVerificationException($"Expected TUF metadata type '{expectedType}', got '{type}'.");
        }

        if (!signed.TryGetProperty("expires", out var expiresElement)
            || expiresElement.ValueKind != JsonValueKind.String
            || !DateTimeOffset.TryParse(expiresElement.GetString(), out var expires))
        {
            throw new TufVerificationException("TUF metadata expiry is invalid.");
        }

        if (expires <= DateTimeOffset.UtcNow)
        {
            throw new TufVerificationException("TUF metadata has expired.");
        }

        roleName ??= expectedType;
        if (!roles.TryGetValue(roleName, out var role))
        {
            throw new TufVerificationException($"Root metadata does not define role '{roleName}'.");
        }

        if (role.Threshold <= 0)
        {
            throw new TufVerificationException($"Role '{roleName}' has an invalid signature threshold.");
        }

        var canonical = TufCanonicalJson.Encode(signed);
        var validSignatures = 0;
        var seenKeyIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var signature in signatures)
        {
            if (!role.KeyIds.Contains(signature.KeyId, StringComparer.Ordinal))
            {
                continue;
            }

            if (!seenKeyIds.Add(signature.KeyId))
            {
                continue;
            }

            if (!keys.TryGetValue(signature.KeyId, out var key))
            {
                throw new TufVerificationException($"Root metadata does not contain key '{signature.KeyId}'.");
            }

            if (!string.Equals(key.KeyType, ExpectedKeyType, StringComparison.Ordinal))
            {
                throw new TufVerificationException($"Unsupported TUF key type '{key.KeyType}'.");
            }

            if (VerifySignature(key.KeyVal.Public, signature.Sig, canonical))
            {
                validSignatures++;
            }
        }

        if (validSignatures < role.Threshold)
        {
            throw new TufVerificationException(
                $"TUF metadata for role '{roleName}' has insufficient valid signatures.");
        }
    }

    private static bool VerifySignature(string publicKeyBase64, string signatureBase64, ReadOnlySpan<byte> payload)
    {
        try
        {
            var publicKeyBytes = Convert.FromBase64String(publicKeyBase64);
            var signatureBytes = Convert.FromBase64String(signatureBase64);
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(publicKeyBytes, out _);
            return ecdsa.VerifyData(payload, signatureBytes, HashAlgorithmName.SHA256);
        }
        catch (FormatException ex)
        {
            throw new TufVerificationException("TUF key or signature encoding is invalid.", ex);
        }
        catch (CryptographicException ex)
        {
            throw new TufVerificationException("TUF signature verification failed.", ex);
        }
    }
}
