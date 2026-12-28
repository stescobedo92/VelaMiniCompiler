using System.Globalization;
using Vela.Packages.Tuf;

namespace Vela.Registry.Server;

/// <summary>Creates and renews the trust root on the operator's own computer.</summary>
internal static class RegistryTrustCommands
{
    private const string RootKeyFile = "root.key.pem";
    private const string OldKeyAdvice = $"If '{RootKeyFile}.old' is there, a renewal stopped before its end: give that file the name '{RootKeyFile}' and try again.";
    private static readonly TimeSpan RootLifetime = TimeSpan.FromDays(365);

    public static void Initialize(string directory, TimeProvider clock, TextWriter output)
    {
        var (offline, keys) = Paths(directory);
        if (Directory.Exists(offline) || Directory.Exists(keys))
        {
            throw new InvalidOperationException($"'{directory}' already has trust files. A new root would break the trust of every client; use renew-trust instead.");
        }

        CreatePrivateDirectory(offline);
        CreatePrivateDirectory(keys);
        using var root = TufSigningKey.Create();
        using var targets = TufSigningKey.Create();
        root.Save(Path.Combine(offline, RootKeyFile));
        targets.Save(Path.Combine(keys, RegistryTrust.TargetsKeyFile));
        var expires = clock.GetUtcNow() + RootLifetime;
        var content = TufDocuments.SignRoot(1, expires, (root.Id, root.PublicKey), (targets.Id, targets.PublicKey), root);
        File.WriteAllBytes(Path.Combine(keys, "1.root.json"), content);
        using var trust = RegistryTrust.Load(keys, null, clock.GetUtcNow());
        output.WriteLine($"Trust root created. Fingerprint: {trust.Root.Fingerprint}");
        output.WriteLine($"  {offline}: keep it offline with a backup. It never goes to the server.");
        output.WriteLine($"  {keys}: copy its content to the server's keys directory.");
        output.WriteLine($"The root expires on {expires:yyyy-MM-dd}. Run 'vela-registry renew-trust --dir {directory}' before that.");
    }

    /// <summary>Signs the next root. The current root key signs it, and so does the one that replaces it.</summary>
    public static void Renew(string directory, bool newRootKey, bool newTargetsKey, TimeProvider clock, TextWriter output)
    {
        var (offline, keys) = Paths(directory);
        var roots = new Dictionary<int, byte[]>();
        RegistryTrust.ReadRoots(keys, roots);
        var current = RegistryTrust.Verify(roots);
        var rootPath = Path.Combine(offline, RootKeyFile);
        if (!File.Exists(rootPath))
        {
            throw new InvalidOperationException($"'{rootPath}' does not exist. {OldKeyAdvice}");
        }

        using var root = TufSigningKey.Load(rootPath);
        if (!current.Signed.Roles[TufVerifier.RootRole].KeyIds.Contains(root.Id, StringComparer.Ordinal))
        {
            throw new InvalidOperationException($"'{rootPath}' is not the root key of this registry. {OldKeyAdvice}");
        }

        var targetsPath = Path.Combine(keys, RegistryTrust.TargetsKeyFile);
        using var targets = newTargetsKey ? TufSigningKey.Create() : TufSigningKey.Load(targetsPath);
        using var nextRoot = newRootKey ? TufSigningKey.Create() : null;
        var version = current.Version + 1;
        var expires = clock.GetUtcNow() + RootLifetime;
        var content = nextRoot is null
            ? TufDocuments.SignRoot(version, expires, (root.Id, root.PublicKey), (targets.Id, targets.PublicKey), root)
            : TufDocuments.SignRoot(version, expires, (nextRoot.Id, nextRoot.PublicKey), (targets.Id, targets.PublicKey), root, nextRoot);
        roots.Add(version, content);
        var fingerprint = RegistryTrust.Verify(roots).Fingerprint;

        // Everything is on the disk before a file takes its name, so a full disk or a missing permission leaves the keys that work.
        var name = version.ToString(CultureInfo.InvariantCulture) + ".root.json";
        var rootDocument = Path.Combine(keys, name);
        using (var stream = File.Create(rootDocument + ".new"))
        {
            stream.Write(content);
            stream.Flush(flushToDisk: true);
        }

        if (nextRoot is not null)
        {
            SaveNew(nextRoot, rootPath);
        }

        if (newTargetsKey)
        {
            SaveNew(targets, targetsPath);
        }

        if (nextRoot is not null)
        {
            Replace(rootPath);
        }

        if (newTargetsKey)
        {
            Replace(targetsPath);
        }

        File.Move(rootDocument + ".new", rootDocument);
        output.WriteLine($"{name} created, valid until {expires:yyyy-MM-dd}. Fingerprint for new clients: {fingerprint}");
        // The server also needs the key when a renewal that stopped had created it.
        var sameTargetsKey = current.Signed.Roles[TufVerifier.TargetsRole].KeyIds.Contains(targets.Id, StringComparer.Ordinal);
        output.WriteLine($"Copy {(sameTargetsKey ? name : name + " and " + RegistryTrust.TargetsKeyFile)} to the server's keys directory and restart the server.");
        if (nextRoot is not null)
        {
            output.WriteLine($"'{rootPath}' is the new root key: replace the one of your backup. The next roots need it, not '{RootKeyFile}.old'.");
        }
    }

    private static void SaveNew(TufSigningKey key, string path)
    {
        // A renewal that stopped can have left one. No document names it.
        File.Delete(path + ".new");
        key.Save(path + ".new");
    }

    private static void Replace(string path)
    {
        File.Move(path, path + ".old", overwrite: true);
        File.Move(path + ".new", path);
    }

    private static (string Offline, string Keys) Paths(string directory)
    {
        directory = Path.GetFullPath(directory);
        return (Path.Combine(directory, "offline"), Path.Combine(directory, "keys"));
    }

    private static void CreatePrivateDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
        }
        else
        {
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
