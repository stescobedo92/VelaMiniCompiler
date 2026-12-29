using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Vela.Packages.Tuf;

/// <summary>Verifies simplified single-role TUF root and targets metadata.</summary>
public static class TufVerifier
{
    internal const string RootRole = "root";
    internal const string TargetsRole = "targets";

    /// <summary>The most root versions one restore walks through (TUF §5.3); a registry further ahead must be re-pinned.</summary>
    internal const int MaxRootRotations = 64;

    private const string ExpectedKeyType = "ecdsa-sha2-nistp256";
    private const string ArchiveTargetSuffix = "/package" + VelaDependencyArchive.Extension;

    private static readonly JsonDocumentOptions EnvelopeOptions = new() { AllowDuplicateProperties = false };

    /// <summary>Validates <paramref name="targetsJson"/> against <paramref name="rootJson"/> and returns the target map.</summary>
    /// <remarks>
    /// The root is only checked against its own keys, so this establishes no trust anchor by itself; registry
    /// restores go through the pinned-root flow in <see cref="VelaRestoreClient"/> instead.
    /// </remarks>
    public static IReadOnlyDictionary<string, TufTargetFile> VerifyTargets(string rootJson, string targetsJson)
    {
        if (string.IsNullOrWhiteSpace(rootJson) || string.IsNullOrWhiteSpace(targetsJson))
        {
            throw new TufVerificationException("TUF metadata is empty.");
        }

        var root = LoadTrustedRoot(rootJson);
        EnsureNotExpired(root.Expires);
        return VerifyTargets(root, targetsJson, minimumVersion: 0).Targets;
    }

    /// <summary>Computes the lowercase hex SHA-256 digest of a file.</summary>
    public static string ComputeSha256Hex(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    /// <summary>Builds the registry-relative archive path checked against targets metadata.</summary>
    public static string BuildArchiveTargetPath(string packageName, string version) =>
        $"{packageName}/{version}{ArchiveTargetSuffix}";

    /// <summary>
    /// Returns the version segment of <paramref name="targetPath"/> when it is an archive path of
    /// <paramref name="packageName"/> (the inverse of <see cref="BuildArchiveTargetPath"/>); the segment is not validated.
    /// </summary>
    internal static bool TryGetArchiveTargetVersion(string targetPath, string packageName, out ReadOnlySpan<char> version)
    {
        var path = targetPath.AsSpan();
        if (path.Length > packageName.Length + 1 + ArchiveTargetSuffix.Length
            && path.StartsWith(packageName, StringComparison.Ordinal)
            && path[packageName.Length] == '/'
            && path.EndsWith(ArchiveTargetSuffix, StringComparison.Ordinal))
        {
            version = path[(packageName.Length + 1)..^ArchiveTargetSuffix.Length];
            return true;
        }

        version = default;
        return false;
    }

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

        if (target.Hashes?.Sha256 is null)
        {
            throw new TufVerificationException("TUF target metadata does not provide a SHA-256 hash.");
        }

        var digest = ComputeSha256Hex(archivePath);
        if (!string.Equals(digest, target.Hashes.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new TufVerificationException("Archive SHA-256 does not match signed TUF targets metadata.");
        }
    }

    /// <summary>Parses root metadata signed by a threshold of its own root keys; expiry is not checked.</summary>
    /// <remarks>
    /// Used for roots that are trusted by other means (a pinned or explicitly configured root) or as the
    /// trust-on-first-use candidate. A locally trusted root may have expired; freshness is enforced on the
    /// root the registry currently serves by <see cref="UpdateRoot(TufTrustedRoot, TufRootCandidate)"/>.
    /// </remarks>
    internal static TufTrustedRoot LoadTrustedRoot(string rootJson) => LoadTrustedRoot(ParseRoot(rootJson));

    /// <inheritdoc cref="LoadTrustedRoot(string)" />
    internal static TufTrustedRoot LoadTrustedRoot(TufRootCandidate root)
    {
        ArgumentNullException.ThrowIfNull(root);
        VerifyThreshold(root.Signatures, root.CanonicalSigned, root.Signed, RootRole, "its own root keys");
        return new TufTrustedRoot(root.Signed, root.Version, root.Expires, root.CanonicalSigned, root.Json);
    }

    /// <summary>Parses root metadata and computes its canonical signed bytes; no signature is checked yet.</summary>
    internal static TufRootCandidate ParseRoot(string rootJson)
    {
        using var document = ParseEnvelope(rootJson);
        var signedElement = GetSignedElement(document);
        var header = ReadHeader(signedElement, RootRole);
        var signed = DeserializeRoot(signedElement);
        var canonical = TufCanonicalJson.Encode(signedElement);
        return new TufRootCandidate(signed, header.Version, header.Expires, canonical, ReadSignatures(document), rootJson);
    }

    /// <summary>Moves trust from <paramref name="trusted"/> to the root the registry serves now (TUF §5.3).</summary>
    /// <returns>The root to trust from now on.</returns>
    /// <exception cref="TufVerificationException">
    /// The served root is older than the trusted one (rollback), differs from it at the same version, is not signed
    /// by a threshold of both the trusted root's keys and its own keys, or has expired (freeze attack).
    /// </exception>
    internal static TufTrustedRoot UpdateRoot(TufTrustedRoot trusted, string newRootJson) =>
        UpdateRoot(trusted, ParseRoot(newRootJson));

    /// <inheritdoc cref="UpdateRoot(TufTrustedRoot, string)" />
    /// <remarks>
    /// A newer root is accepted in one step when the trusted keys signed it, so a registry that publishes only its
    /// latest root can still rotate once between restores; longer chains go through <see cref="RotateRoot"/> first.
    /// </remarks>
    internal static TufTrustedRoot UpdateRoot(TufTrustedRoot trusted, TufRootCandidate latest)
    {
        ArgumentNullException.ThrowIfNull(trusted);
        ArgumentNullException.ThrowIfNull(latest);
        if (latest.Version < trusted.Version)
        {
            throw new TufVerificationException(
                $"Registry root metadata version {latest.Version} is older than the trusted version {trusted.Version} (rollback).");
        }

        if (latest.Version == trusted.Version)
        {
            if (!latest.CanonicalSigned.AsSpan().SequenceEqual(trusted.CanonicalSigned))
            {
                throw new TufVerificationException(
                    $"Registry root metadata version {latest.Version} differs from the trusted root with the same version (same-version replacement).");
            }

            EnsureNotExpired(latest.Expires);
            return trusted;
        }

        var updated = VerifyRotation(trusted, latest);
        EnsureNotExpired(latest.Expires);
        return updated;
    }

    /// <summary>Applies one step of a root rotation chain (TUF §5.3.4-5.3.5).</summary>
    /// <remarks>
    /// Expiry is not checked: roots in the middle of a chain may have expired, only the final one must be fresh,
    /// which <see cref="UpdateRoot(TufTrustedRoot, TufRootCandidate)"/> enforces.
    /// </remarks>
    /// <exception cref="TufVerificationException">
    /// <paramref name="next"/> is not exactly the version after <paramref name="trusted"/> (a gap, repeat or rollback),
    /// or is not signed by a threshold of both the trusted root's keys and its own keys.
    /// </exception>
    internal static TufTrustedRoot RotateRoot(TufTrustedRoot trusted, TufRootCandidate next)
    {
        ArgumentNullException.ThrowIfNull(trusted);
        ArgumentNullException.ThrowIfNull(next);
        if (next.Version != trusted.Version + 1)
        {
            throw new TufVerificationException(
                $"Root metadata published as version {trusted.Version + 1} holds version {next.Version}; each rotation "
                + "must increase the version by exactly one.");
        }

        return VerifyRotation(trusted, next);
    }

    /// <summary>Verifies targets metadata against <paramref name="root"/>.</summary>
    /// <param name="root">The trusted root.</param>
    /// <param name="targetsJson">The targets metadata served by the registry.</param>
    /// <param name="minimumVersion">The highest targets version seen before; lower versions are a rollback.</param>
    internal static TufVerifiedTargets VerifyTargets(TufTrustedRoot root, string targetsJson, int minimumVersion)
    {
        ArgumentNullException.ThrowIfNull(root);
        using var document = ParseEnvelope(targetsJson);
        var signedElement = GetSignedElement(document);
        var header = ReadHeader(signedElement, TargetsRole);
        var canonical = TufCanonicalJson.Encode(signedElement);
        VerifyThreshold(ReadSignatures(document), canonical, root.Signed, TargetsRole, "the trusted root");

        if (header.Version < minimumVersion)
        {
            throw new TufVerificationException(
                $"Registry targets metadata version {header.Version} is older than the previously seen version {minimumVersion} (rollback).");
        }

        EnsureNotExpired(header.Expires);

        // Only the exact "signed" element whose canonical bytes were verified is ever deserialized, so
        // unsigned sibling members (for example a case-variant "Signed") cannot reach the result.
        var targets = Deserialize(signedElement, TufJsonContext.Default.TufTargetsSigned, "Targets");
        if (targets.Targets is null || targets.Targets.Count == 0)
        {
            throw new TufVerificationException("Targets metadata does not contain any targets.");
        }

        foreach (var (_, target) in targets.Targets)
        {
            if (target?.Hashes?.Sha256 is null || target.Length < 0)
            {
                throw new TufVerificationException("Targets metadata contains a malformed target entry.");
            }
        }

        return new TufVerifiedTargets(header.Version, targets.Targets);
    }

    // A new root must be signed by a threshold of the keys trusted so far and of the keys it introduces itself.
    private static TufTrustedRoot VerifyRotation(TufTrustedRoot trusted, TufRootCandidate next)
    {
        VerifyThreshold(next.Signatures, next.CanonicalSigned, trusted.Signed, RootRole, $"the trusted root (version {trusted.Version})");
        VerifyThreshold(next.Signatures, next.CanonicalSigned, next.Signed, RootRole, "its own root keys");
        return new TufTrustedRoot(next.Signed, next.Version, next.Expires, next.CanonicalSigned, next.Json);
    }

    private static JsonDocument ParseEnvelope(string json)
    {
        JsonDocument document;
        try
        {
            document = UntrustedJson.Parse(json, EnvelopeOptions);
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

    private static IReadOnlyList<TufSignature> ReadSignatures(JsonDocument document)
    {
        if (!document.RootElement.TryGetProperty("signatures", out var signatures)
            || signatures.ValueKind != JsonValueKind.Array)
        {
            throw new TufVerificationException("TUF metadata is missing signatures.");
        }

        foreach (var signature in signatures.EnumerateArray())
        {
            if (signature.ValueKind != JsonValueKind.Object)
            {
                throw new TufVerificationException("TUF metadata contains an invalid signature entry.");
            }
        }

        return Deserialize(signatures, TufJsonContext.Default.IReadOnlyListTufSignature, "Signature")
            ?? throw new TufVerificationException("TUF metadata is missing signatures.");
    }

    private static (int Version, DateTimeOffset Expires) ReadHeader(JsonElement signed, string expectedType)
    {
        var type = signed.TryGetProperty("_type", out var typeElement) && typeElement.ValueKind == JsonValueKind.String
            ? typeElement.GetString()
            : null;
        if (!string.Equals(type, expectedType, StringComparison.Ordinal))
        {
            throw new TufVerificationException($"Expected TUF metadata type '{expectedType}', got '{type}'.");
        }

        if (!signed.TryGetProperty("version", out var versionElement)
            || versionElement.ValueKind != JsonValueKind.Number
            || !versionElement.TryGetInt32(out var version)
            || version < 1)
        {
            throw new TufVerificationException($"TUF {expectedType} metadata version must be a positive integer.");
        }

        if (!signed.TryGetProperty("expires", out var expiresElement)
            || expiresElement.ValueKind != JsonValueKind.String
            || !DateTimeOffset.TryParseExact(
                expiresElement.GetString(),
                "yyyy-MM-dd'T'HH:mm:ss'Z'",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var expires))
        {
            throw new TufVerificationException("TUF metadata expiry is invalid.");
        }

        return (version, expires);
    }

    private static void EnsureNotExpired(DateTimeOffset expires)
    {
        if (expires <= DateTimeOffset.UtcNow)
        {
            throw new TufVerificationException("TUF metadata has expired.");
        }
    }

    private static TufRootSigned DeserializeRoot(JsonElement signedElement)
    {
        var root = Deserialize(signedElement, TufJsonContext.Default.TufRootSigned, "Root");
        if (root.Keys is null || root.Roles is null)
        {
            throw new TufVerificationException("Root metadata must define keys and roles.");
        }

        return root;
    }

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

    private static void VerifyThreshold(
        IReadOnlyList<TufSignature> signatures,
        ReadOnlySpan<byte> canonical,
        TufRootSigned authority,
        string roleName,
        string authorityDescription)
    {
        if (!authority.Roles.TryGetValue(roleName, out var role) || role?.KeyIds is null)
        {
            throw new TufVerificationException($"Root metadata does not define role '{roleName}'.");
        }

        if (role.Threshold <= 0)
        {
            throw new TufVerificationException($"Role '{roleName}' has an invalid signature threshold.");
        }

        // Count distinct keys, not key ids nor their texts: ids are not derived from the key here, and Base64 can
        // write one key in several ways, so one key listed twice must not satisfy a threshold of two.
        var countedKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var signature in signatures)
        {
            if (signature?.KeyId is null || signature.Sig is null || !ContainsOrdinal(role.KeyIds, signature.KeyId))
            {
                continue;
            }

            if (!authority.Keys.TryGetValue(signature.KeyId, out var key) || key?.KeyVal?.Public is null)
            {
                throw new TufVerificationException($"Root metadata does not contain key '{signature.KeyId}'.");
            }

            if (!string.Equals(key.KeyType, ExpectedKeyType, StringComparison.Ordinal))
            {
                throw new TufVerificationException($"Unsupported TUF key type '{key.KeyType}'.");
            }

            using var publicKey = ImportKey(key.KeyVal.Public);
            var point = publicKey.ExportParameters(includePrivateParameters: false).Q;
            var identity = $"{Convert.ToHexString(point.X!)}:{Convert.ToHexString(point.Y!)}";
            if (!countedKeys.Contains(identity)
                && VerifySignature(publicKey, signature.Sig, canonical)
                && countedKeys.Add(identity)
                && countedKeys.Count >= role.Threshold)
            {
                return;
            }
        }

        throw new TufVerificationException(
            $"TUF metadata for role '{roleName}' has insufficient signatures: it is not signed by a threshold of {authorityDescription}.");
    }

    private static bool ContainsOrdinal(IReadOnlyList<string> values, string value)
    {
        for (var i = 0; i < values.Count; i++)
        {
            if (string.Equals(values[i], value, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static ECDsa ImportKey(string publicKeyBase64)
    {
        var key = ECDsa.Create();
        try
        {
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeyBase64), out _);
            return key;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or PlatformNotSupportedException)
        {
            key.Dispose();
            throw new TufVerificationException("TUF key encoding is invalid.", ex);
        }
    }

    private static bool VerifySignature(ECDsa key, string signatureBase64, ReadOnlySpan<byte> payload)
    {
        try
        {
            return key.VerifyData(payload, Convert.FromBase64String(signatureBase64), HashAlgorithmName.SHA256);
        }
        catch (FormatException ex)
        {
            throw new TufVerificationException("TUF signature encoding is invalid.", ex);
        }
        catch (CryptographicException ex)
        {
            throw new TufVerificationException("TUF signature verification failed.", ex);
        }
    }
}
