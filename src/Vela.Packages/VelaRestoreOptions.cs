namespace Vela.Packages;

/// <summary>Controls which registry metadata <see cref="VelaRestoreClient"/> trusts.</summary>
/// <remarks>
/// The first successful TUF verification for a registry source pins that registry's root in
/// <see cref="TrustStoreDirectory"/> (trust on first use). From then on TUF metadata is required for the source,
/// a replacement root is accepted only when the pinned root's keys sign it (directly, or through a chain of
/// <c>tuf/&lt;version&gt;.root.json</c> rotations each signed by the root before it), and targets metadata may not
/// go back to an older version. First trust is never established over plain HTTP (loopback excepted) unless
/// <see cref="AllowInsecureTrustOnFirstUse"/> is set, because an on-path attacker could substitute its own root.
/// </remarks>
public sealed class VelaRestoreOptions
{
    /// <summary>Environment variable that overrides <see cref="TrustStoreDirectory"/>.</summary>
    public const string TrustDirectoryVariable = "VELA_TRUST_DIR";

    /// <summary>Environment variable naming a <c>root.json</c> to trust instead of the registry's own root.</summary>
    public const string TrustedRootVariable = "VELA_TUF_ROOT";

    /// <summary>Environment variable that, when <c>1</c> or <c>true</c>, allows HTTP(S) registries without TUF metadata.</summary>
    public const string AllowUnsignedVariable = "VELA_ALLOW_UNSIGNED";

    /// <summary>Environment variable that, when <c>1</c> or <c>true</c>, allows first trust over plain HTTP.</summary>
    public const string AllowInsecureTofuVariable = "VELA_ALLOW_INSECURE_TOFU";

    /// <summary>Gets the directory holding one pinned-root record per registry source.</summary>
    public string TrustStoreDirectory { get; init; } = DefaultTrustStoreDirectory;

    /// <summary>Gets the path of a <c>root.json</c> trusted for every source; it takes precedence over roots pinned on first use.</summary>
    public string? TrustedRootPath { get; init; }

    /// <summary>
    /// Gets whether an HTTP(S) registry with no pinned root may be restored from when it serves no TUF metadata.
    /// Registries that do serve metadata are still verified, and a pinned source always requires it.
    /// </summary>
    public bool AllowUnsignedHttp { get; init; }

    /// <summary>
    /// Gets whether trust on first use may anchor a registry root fetched over plain HTTP. Loopback
    /// registries are always allowed. Enabling this for remote registries lets an on-path attacker
    /// substitute its own root keys on first contact; prefer HTTPS or <see cref="TrustedRootPath"/>.
    /// </summary>
    public bool AllowInsecureTrustOnFirstUse { get; init; }

    /// <summary>
    /// Gets an optional callback invoked with the normalized source and root fingerprint whenever a
    /// registry root is pinned for the first time, so hosts can surface the new trust anchor to users.
    /// </summary>
    public Action<string, string>? OnTrustAnchored { get; init; }

    /// <summary>Gets the default trust store directory, <c>~/.vela/trust</c>.</summary>
    public static string DefaultTrustStoreDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".vela", "trust");

    /// <summary>
    /// Creates options from <c>VELA_TRUST_DIR</c>, <c>VELA_TUF_ROOT</c>, <c>VELA_ALLOW_UNSIGNED</c>
    /// and <c>VELA_ALLOW_INSECURE_TOFU</c>.
    /// </summary>
    public static VelaRestoreOptions FromEnvironment()
    {
        var directory = Environment.GetEnvironmentVariable(TrustDirectoryVariable);
        var root = Environment.GetEnvironmentVariable(TrustedRootVariable);
        var allowUnsigned = Environment.GetEnvironmentVariable(AllowUnsignedVariable)?.Trim();
        var allowInsecureTofu = Environment.GetEnvironmentVariable(AllowInsecureTofuVariable)?.Trim();
        return new VelaRestoreOptions
        {
            TrustStoreDirectory = string.IsNullOrWhiteSpace(directory) ? DefaultTrustStoreDirectory : directory,
            TrustedRootPath = string.IsNullOrWhiteSpace(root) ? null : root,
            AllowUnsignedHttp = allowUnsigned is "1" || string.Equals(allowUnsigned, "true", StringComparison.OrdinalIgnoreCase),
            AllowInsecureTrustOnFirstUse = allowInsecureTofu is "1" || string.Equals(allowInsecureTofu, "true", StringComparison.OrdinalIgnoreCase)
        };
    }
}
