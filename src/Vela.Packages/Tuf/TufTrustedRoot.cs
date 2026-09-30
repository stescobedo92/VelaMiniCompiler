using System.Security.Cryptography;

namespace Vela.Packages.Tuf;

/// <summary>Root metadata whose signatures have been checked, together with the exact bytes that were signed.</summary>
internal sealed class TufTrustedRoot
{
    private string? _fingerprint;

    public TufTrustedRoot(TufRootSigned signed, int version, DateTimeOffset expires, byte[] canonicalSigned, string json)
    {
        Signed = signed;
        Version = version;
        Expires = expires;
        CanonicalSigned = canonicalSigned;
        Json = json;
    }

    public TufRootSigned Signed { get; }

    public int Version { get; }

    public DateTimeOffset Expires { get; }

    /// <summary>Canonical JSON of the signed portion; two roots are the same root exactly when these match.</summary>
    public byte[] CanonicalSigned { get; }

    /// <summary>The metadata envelope as served, including signatures, so it can be persisted and re-verified.</summary>
    public string Json { get; }

    /// <summary>Lowercase hex SHA-256 of <see cref="CanonicalSigned"/>.</summary>
    public string Fingerprint => _fingerprint ??= Convert.ToHexStringLower(SHA256.HashData(CanonicalSigned));

    /// <summary>Returns whether both roots delegate <paramref name="roleName"/> to the same keys with the same threshold.</summary>
    public bool HasSameRole(TufTrustedRoot other, string roleName)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (!Signed.Roles.TryGetValue(roleName, out var mine) || !other.Signed.Roles.TryGetValue(roleName, out var theirs)
            || mine?.KeyIds is null || theirs?.KeyIds is null || mine.Threshold != theirs.Threshold)
        {
            return false;
        }

        var myKeys = CollectPublicKeys(Signed, mine);
        return myKeys.SetEquals(CollectPublicKeys(other.Signed, theirs));
    }

    private static HashSet<string> CollectPublicKeys(TufRootSigned root, TufRoleDefinition role)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var keyId in role.KeyIds)
        {
            if (keyId is not null && root.Keys.TryGetValue(keyId, out var key) && key?.KeyVal?.Public is { } publicKey)
            {
                keys.Add(publicKey);
            }
        }

        return keys;
    }
}

/// <summary>Root metadata that has been parsed but whose signatures have not been checked yet.</summary>
internal sealed class TufRootCandidate
{
    public TufRootCandidate(
        TufRootSigned signed,
        int version,
        DateTimeOffset expires,
        byte[] canonicalSigned,
        IReadOnlyList<TufSignature> signatures,
        string json)
    {
        Signed = signed;
        Version = version;
        Expires = expires;
        CanonicalSigned = canonicalSigned;
        Signatures = signatures;
        Json = json;
    }

    public TufRootSigned Signed { get; }

    public int Version { get; }

    public DateTimeOffset Expires { get; }

    public byte[] CanonicalSigned { get; }

    public IReadOnlyList<TufSignature> Signatures { get; }

    public string Json { get; }
}

/// <summary>Targets metadata whose signatures and freshness have been checked.</summary>
internal sealed record TufVerifiedTargets(int Version, IReadOnlyDictionary<string, TufTargetFile> Targets);
