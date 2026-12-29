using System.Globalization;
using System.Text;
using Vela.Packages.Tuf;

namespace Vela.Registry.Server;

/// <summary>The online targets key and the public root chain, loaded from the keys directory.</summary>
internal sealed class RegistryTrust : IDisposable
{
    public const string TargetsKeyFile = "targets.key.pem";
    private const string RootSuffix = ".root.json";

    private const string CopyAgain =
        "Copy it from a place where it is intact: the folder 'tuf' of the server's data or of the static feed, the keys directory of the server, or the one "
        + "where the root key is stored. Sign another one with its number only if the server has never had it, because clients reject a different one. If you "
        + "lost the root key and created another root, remove the documents of the previous one.";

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

        foreach (var (version, content) in published.OrderBy(static root => root.Key))
        {
            if (!IsSameRoot(content, roots[version]))
            {
                throw new InvalidOperationException(
                    $"The {version}{RootSuffix} of '{keysPath}' is not the one of '{publishedPath}', which clients already have, and they reject another one. "
                    + $"If you lost the root key and created another root, leave only its files in '{keysPath}' and delete '{publishedPath}': every client has to "
                    + "trust it by hand. If not, move that document and the later ones out of the keys directory, here and where the root key is stored, copy there the "
                    + "published ones, and run 'vela-registry renew-trust --dir DIR' there with the same options as before.");
            }
        }

        var trusted = Verify(roots);

        // A server of an older version can have published such a root, and stopping it does not help its clients.
        if (!published.ContainsKey(trusted.Version))
        {
            RefuseReplacedTargetsKey(roots);
        }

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
        TufTrustedRoot? trusted = null;
        foreach (var version in roots.Keys.Order())
        {
            if (trusted is not null && version != trusted.Version + 1)
            {
                throw new InvalidOperationException($"{trusted.Version + 1}{RootSuffix} is missing. {CopyAgain}");
            }

            try
            {
                var candidate = Parse(roots[version]);
                if (candidate.Version != version)
                {
                    throw new TufVerificationException($"It holds version {candidate.Version}.");
                }

                trusted = trusted is null ? TufVerifier.LoadTrustedRoot(candidate) : TufVerifier.RotateRoot(trusted, candidate);
            }
            catch (TufVerificationException exception)
            {
                throw new InvalidOperationException($"{version}{RootSuffix} is not valid: {exception.Message} {CopyAgain}", exception);
            }
        }

        return trusted ?? throw new ArgumentException("There is no root.", nameof(roots));
    }

    /// <summary>Refuses a verified chain when its latest root names a targets key that an earlier one replaced, which clients would accept again.</summary>
    internal static void RefuseReplacedTargetsKey(IReadOnlyDictionary<int, byte[]> roots)
    {
        var replaced = new HashSet<string>(StringComparer.Ordinal);
        IReadOnlyList<string> current = [];
        foreach (var version in roots.Keys.Order())
        {
            var next = Parse(roots[version]).Signed.Roles.TryGetValue(TufVerifier.TargetsRole, out var role) ? role.KeyIds : [];
            replaced.UnionWith(current.Except(next, StringComparer.Ordinal));
            current = next;
        }

        if (replaced.Overlaps(current))
        {
            throw new InvalidOperationException(
                $"{roots.Keys.Max()}{RootSuffix} names a targets key that an earlier root replaced, so somebody else can have it. Create another one with "
                + "'vela-registry renew-trust --dir DIR --new-targets-key' where the root key is stored.");
        }
    }

    /// <summary>Compares the signed content, as a client does.</summary>
    private static bool IsSameRoot(byte[] published, byte[] root)
    {
        if (published.AsSpan().SequenceEqual(root))
        {
            return true;
        }

        try
        {
            return Signed(published).SequenceEqual(Signed(root));
        }
        catch (TufVerificationException)
        {
            // A published copy that is damaged takes the content of the keys directory again. Verify reports a damaged document of that one.
            return true;
        }

        // The signature shows that nothing is damaged.
        static ReadOnlySpan<byte> Signed(byte[] content) => TufVerifier.LoadTrustedRoot(Parse(content)).CanonicalSigned;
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
