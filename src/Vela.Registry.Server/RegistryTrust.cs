using System.Globalization;
using System.Text;
using Vela.Packages.Tuf;

namespace Vela.Registry.Server;

/// <summary>The online targets key and the public root chain, loaded from the keys directory.</summary>
internal sealed class RegistryTrust : IDisposable
{
    public const string TargetsKeyFile = "targets.key.pem";
    private const string RootSuffix = ".root.json";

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
    /// delegates targets to the online key. Clients would reject anything else, so the server refuses to start with it.
    /// </summary>
    /// <param name="keysPath">The directory with <c>targets.key.pem</c> and <c>N.root.json</c>.</param>
    /// <param name="publishedPath">Where earlier public roots were kept, so removing one from the keys directory never breaks the chain.</param>
    /// <param name="now">The current time.</param>
    public static RegistryTrust Load(string keysPath, string? publishedPath, DateTimeOffset now)
    {
        var keyPath = Path.Combine(keysPath, TargetsKeyFile);
        var roots = new Dictionary<int, byte[]>();
        ReadRoots(publishedPath, roots);
        ReadRoots(keysPath, roots);
        if (!File.Exists(keyPath) || roots.Count == 0)
        {
            throw new InvalidOperationException(
                $"'{keysPath}' needs {TargetsKeyFile} and at least one N{RootSuffix}. Run 'vela-registry init-trust --out DIR' on your own "
                + "computer and copy the content of DIR/keys, never DIR/offline.");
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
            foreach (var version in roots.Keys.Order())
            {
                var candidate = TufVerifier.ParseRoot(Encoding.UTF8.GetString(roots[version]));
                if (candidate.Version != version)
                {
                    throw new TufVerificationException($"{version}{RootSuffix} holds version {candidate.Version}.");
                }

                trusted = trusted is null ? TufVerifier.LoadTrustedRoot(candidate) : TufVerifier.RotateRoot(trusted, candidate);
            }

            return trusted ?? throw new TufVerificationException("there is no root metadata.");
        }
        catch (TufVerificationException exception)
        {
            throw new InvalidOperationException("The root metadata chain is invalid: " + exception.Message, exception);
        }
    }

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
