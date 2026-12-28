using System.Globalization;
using System.Text;
using Vela.Packages.Tuf;

namespace Vela.Registry.Server;

/// <summary>The online targets key and the public root chain, loaded from the keys directory.</summary>
internal sealed class RegistryTrust : IDisposable
{
    public const string TargetsKeyFile = "targets.key.pem";
    private const string RootSuffix = ".root.json";
    private const string RestoreAdvice =
        "If a root is already published, delete every N" + RootSuffix + " of the keys directory, on the server and where the root key is stored, and copy there "
        + "the published ones, from the folder 'tuf' of the server's data or of the static feed. Then run 'vela-registry renew-trust --dir DIR' where the "
        + "root key is stored.";

    private readonly Dictionary<int, byte[]> _roots;

    private RegistryTrust(TufSigningKey targetsKey, Dictionary<int, byte[]> roots, TufTrustedRoot root)
    {
        TargetsKey = targetsKey;
        _roots = roots;
        Root = root;
    }

    public TufSigningKey TargetsKey { get; }

    /// <summary>Gets the latest root.</summary>
    public TufTrustedRoot Root { get; }

    /// <summary>Gets every published root by version.</summary>
    public IReadOnlyDictionary<int, byte[]> Roots => _roots;

    /// <summary>
    /// Loads and verifies the key material: each root is signed by the one before it, the latest one is not expired and
    /// delegates targets to the online key, and none replaces another one of its version. Clients would reject anything else,
    /// so the server refuses to start with it.
    /// </summary>
    /// <param name="keysPath">The directory with <c>targets.key.pem</c> and <c>N.root.json</c>.</param>
    /// <param name="publishedPath">Where the public roots that clients already know were kept, so removing one from the keys directory never breaks the chain.</param>
    /// <param name="now">The current time.</param>
    public static RegistryTrust Load(string keysPath, string? publishedPath, DateTimeOffset now)
    {
        var keyPath = Path.Combine(keysPath, TargetsKeyFile);
        var published = new Dictionary<int, byte[]>();
        ReadRoots(publishedPath, published);
        var roots = new Dictionary<int, byte[]>(published);
        ReadRoots(keysPath, roots);
        if (!File.Exists(keyPath) || roots.Count == 0)
        {
            throw new InvalidOperationException(
                $"'{keysPath}' needs {TargetsKeyFile} and at least one N{RootSuffix}. Run 'vela-registry init-trust --out DIR' on your own "
                + "computer and copy the content of DIR/keys, never DIR/offline.");
        }

        foreach (var (version, content) in published)
        {
            if (!IsSameRoot(content, roots[version]))
            {
                throw new InvalidOperationException(
                    $"The {version}{RootSuffix} of '{keysPath}' is not the one of '{publishedPath}', which clients already have, and they reject another one. "
                    + $"{RestoreAdvice} If you lost the root key and created another root, leave only its files in '{keysPath}' and delete '{publishedPath}': every client has to trust it by hand.");
            }
        }

        var trusted = Verify(roots);
        if (trusted.Expires <= now)
        {
            throw new InvalidOperationException(
                $"The root metadata expired on {trusted.Expires:yyyy-MM-dd}. Run 'vela-registry renew-trust --dir DIR' where the root key is stored.");
        }

        var key = TufSigningKey.Load(keyPath);
        if (!trusted.Signed.Roles.TryGetValue(TufVerifier.TargetsRole, out var role) || role.Threshold != 1
            || !role.KeyIds.Any(id => trusted.Signed.Keys.TryGetValue(id, out var allowed) && allowed.KeyVal.Public == key.PublicKey)
            || !role.KeyIds.Contains(key.Id, StringComparer.Ordinal))
        {
            key.Dispose();
            throw new InvalidOperationException($"{TargetsKeyFile} is not the targets key named by {trusted.Version}{RootSuffix}.");
        }

        return new RegistryTrust(key, roots, trusted);
    }

    /// <summary>Copies the public roots to a directory that holds no key.</summary>
    public void PublishRoots(string directory)
    {
        Directory.CreateDirectory(directory);
        foreach (var (version, content) in _roots)
        {
            var path = Path.Combine(directory, version.ToString(CultureInfo.InvariantCulture) + RootSuffix);
            if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(content))
            {
                var staged = path + ".tmp";
                File.WriteAllBytes(staged, content);
                File.Move(staged, path, overwrite: true);
            }
        }
    }

    public void Dispose() => TargetsKey.Dispose();

    /// <summary>Walks the chain the way a client does and returns the latest root.</summary>
    internal static TufTrustedRoot Verify(IReadOnlyDictionary<int, byte[]> roots)
    {
        try
        {
            TufTrustedRoot? trusted = null;
            var replaced = new HashSet<string>(StringComparer.Ordinal);
            foreach (var version in roots.Keys.Order())
            {
                var candidate = Parse(roots[version]);
                if (candidate.Version != version)
                {
                    throw new TufVerificationException($"{version}{RootSuffix} holds version {candidate.Version}.");
                }

                var previous = trusted;
                trusted = previous is null ? TufVerifier.LoadTrustedRoot(candidate) : TufVerifier.RotateRoot(previous, candidate);

                // Somebody else can have a targets key that was replaced. Clients would accept it again, so no later root may name it.
                var targetsKeys = TargetsKeys(trusted);
                if (previous is not null)
                {
                    replaced.UnionWith(TargetsKeys(previous).Except(targetsKeys, StringComparer.Ordinal));
                }

                if (replaced.Overlaps(targetsKeys))
                {
                    throw new TufVerificationException($"{version}{RootSuffix} names a targets key that an earlier root replaced.");
                }
            }

            return trusted ?? throw new TufVerificationException("there is no root metadata.");
        }
        catch (TufVerificationException exception)
        {
            throw new InvalidOperationException($"The root metadata chain is invalid: {exception.Message} {RestoreAdvice}", exception);
        }
    }

    private static IReadOnlyList<string> TargetsKeys(TufTrustedRoot root) =>
        root.Signed.Roles.TryGetValue(TufVerifier.TargetsRole, out var role) ? role.KeyIds : [];

    /// <summary>Compares the signed content, as a client does.</summary>
    private static bool IsSameRoot(byte[] published, byte[] root)
    {
        if (published.AsSpan().SequenceEqual(root))
        {
            return true;
        }

        try
        {
            return TufVerifier.LoadTrustedRoot(Parse(published)).CanonicalSigned.AsSpan().SequenceEqual(Parse(root).CanonicalSigned);
        }
        catch (TufVerificationException)
        {
            // A copy that is damaged, so its signature too, takes the content of the keys directory again. Verify reports a damaged document of that one.
            return true;
        }
    }

    internal static TufRootCandidate Parse(byte[] content) => TufVerifier.ParseRoot(Encoding.UTF8.GetString(content));

    internal static void ReadRoots(string? directory, Dictionary<int, byte[]> roots)
    {
        if (directory is null || !Directory.Exists(directory))
        {
            return;
        }

        foreach (var path in Directory.EnumerateFiles(directory, "*" + RootSuffix))
        {
            var number = Path.GetFileName(path)[..^RootSuffix.Length];
            if (int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var version)
                && version > 0 && version.ToString(CultureInfo.InvariantCulture) == number)
            {
                roots[version] = File.ReadAllBytes(path);
            }
        }
    }
}
