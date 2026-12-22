namespace Vela.Packages;

/// <summary>Controls which registry metadata <see cref="VelaRestoreClient"/> trusts.</summary>
/// <remarks>
/// By default, a signed registry is trusted only through an explicit <see cref="TrustedRootPath"/> or a root
/// already pinned in <see cref="TrustStoreDirectory"/>. If <see cref="TrustOnFirstUse"/> is explicitly enabled,
/// the first successful TUF verification pins that registry's root. From then on TUF metadata is required for
/// the source, a replacement root is accepted only when the pinned root's keys sign it (directly, or through a
/// chain of <c>tuf/&lt;version&gt;.root.json</c> rotations each signed by the root before it), and targets metadata
/// may not go back to an older version. First trust is never established over plain HTTP (loopback excepted)
/// unless <see cref="AllowInsecureTrustOnFirstUse"/> is set, because an on-path attacker could substitute its
/// own root. A metadata-less registry requires an explicit unsigned opt-in.
/// </remarks>
public sealed record VelaRestoreOptions
{
    /// <summary>Environment variable that overrides <see cref="TrustStoreDirectory"/>.</summary>
    public const string TrustDirectoryVariable = "VELA_TRUST_DIR";

    /// <summary>Environment variable naming a <c>root.json</c> to trust instead of the registry's own root.</summary>
    public const string TrustedRootVariable = "VELA_TUF_ROOT";

    /// <summary>Environment variable that, when <c>1</c> or <c>true</c>, allows HTTP(S) registries without TUF metadata.</summary>
    public const string AllowUnsignedVariable = "VELA_ALLOW_UNSIGNED";

    /// <summary>Environment variable that, when <c>1</c> or <c>true</c>, allows first trust over plain HTTP.</summary>
    public const string AllowInsecureTofuVariable = "VELA_ALLOW_INSECURE_TOFU";

    /// <summary>Environment variable that, when <c>1</c> or <c>true</c>, enables trust on first use.</summary>
    public const string TrustOnFirstUseVariable = "VELA_TRUST_ON_FIRST_USE";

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
    /// Gets whether any registry (file or HTTP(S)) that serves no TUF metadata may be used without verification.
    /// This is an explicit development opt-in. It never downgrades a source with a pinned/explicit root or a
    /// registry serving partial or malformed TUF metadata.
    /// </summary>
    public bool AllowUnsigned { get; init; }

    /// <summary>Gets whether a file registry that serves no TUF metadata may be used without verification.</summary>
    public bool AllowUnsignedFile { get; init; }

    /// <summary>
    /// Gets whether the first verified root served by a signed registry may be pinned without an out-of-band
    /// trusted root. Defaults to <see langword="false"/>, matching the explicit-trust posture shipped in v0.4.0.
    /// </summary>
    public bool TrustOnFirstUse { get; init; }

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

    /// <summary>
    /// Gets whether one client verifies the metadata of each registry only once. Set it for a command that restores many
    /// packages; a client that lives longer must keep looking for newer metadata.
    /// </summary>
    public bool ReuseVerifiedMetadata { get; init; }

    /// <summary>Gets the default trust store directory, <c>~/.vela/trust</c>.</summary>
    public static string DefaultTrustStoreDirectory => Path.Combine(VelaUserDirectory.Location, "trust");

    /// <summary>
    /// Creates options from <c>VELA_TRUST_DIR</c>, <c>VELA_TUF_ROOT</c>, <c>VELA_ALLOW_UNSIGNED</c>,
    /// <c>VELA_TRUST_ON_FIRST_USE</c> and <c>VELA_ALLOW_INSECURE_TOFU</c>.
    /// </summary>
    public static VelaRestoreOptions FromEnvironment()
    {
        var directory = Environment.GetEnvironmentVariable(TrustDirectoryVariable);
        var root = Environment.GetEnvironmentVariable(TrustedRootVariable);
        var allowUnsigned = Environment.GetEnvironmentVariable(AllowUnsignedVariable)?.Trim();
        var allowInsecureTofu = Environment.GetEnvironmentVariable(AllowInsecureTofuVariable)?.Trim();
        var trustOnFirstUse = Environment.GetEnvironmentVariable(TrustOnFirstUseVariable)?.Trim();
        return new VelaRestoreOptions
        {
            TrustStoreDirectory = string.IsNullOrWhiteSpace(directory) ? DefaultTrustStoreDirectory : directory,
            TrustedRootPath = string.IsNullOrWhiteSpace(root) ? null : root,
            AllowUnsignedHttp = allowUnsigned is "1" || string.Equals(allowUnsigned, "true", StringComparison.OrdinalIgnoreCase),
            AllowUnsigned = allowUnsigned is "1" || string.Equals(allowUnsigned, "true", StringComparison.OrdinalIgnoreCase),
            AllowUnsignedFile = allowUnsigned is "1" || string.Equals(allowUnsigned, "true", StringComparison.OrdinalIgnoreCase),
            TrustOnFirstUse = trustOnFirstUse is "1" || string.Equals(trustOnFirstUse, "true", StringComparison.OrdinalIgnoreCase),
            AllowInsecureTrustOnFirstUse = allowInsecureTofu is "1" || string.Equals(allowInsecureTofu, "true", StringComparison.OrdinalIgnoreCase)
        };
    }
}
