using System.Globalization;
using Vela.Packages.Tuf;

namespace Vela.Registry.Server;

/// <summary>Creates and renews the trust root on the operator's own computer.</summary>
internal static class RegistryTrustCommands
{
    private const string RootKeyFile = "root.key.pem";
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
        var version = current.Version + 1;
        var name = version.ToString(CultureInfo.InvariantCulture) + ".root.json";
        var rootDocument = Path.Combine(keys, name);
        var rootPath = Path.Combine(offline, RootKeyFile);
        var targetsPath = Path.Combine(keys, RegistryTrust.TargetsKeyFile);
        if (File.Exists(rootDocument + ".new"))
        {
            // The last renewal stopped before its document had a name, so nobody knows the keys that it created.
            RestoreReplaced(rootPath, current.Signed.Roles[TufVerifier.RootRole]);
            RestoreReplaced(targetsPath, current.Signed.Roles[TufVerifier.TargetsRole]);
        }

        // The key can be the one of a later document that is not here, and then only it can sign the next one.
        using var root = LoadNamed(rootPath, current.Signed.Roles[TufVerifier.RootRole]) ?? throw new InvalidOperationException(
            $"'{rootPath}' does not have the root key that {current.Version}.root.json names. A key that is there can belong to a later root: keep it and copy "
            + $"the root documents of the server that '{keys}' does not have. If none is missing, move it to another folder and put '{RootKeyFile}.old' or the "
            + "key of your backup in its place.");

        // Another key can be the one that '--new-targets-key' replaced because somebody had it.
        using var targets = newTargetsKey ? TufSigningKey.Create() : LoadNamed(targetsPath, current.Signed.Roles[TufVerifier.TargetsRole]) ?? throw new InvalidOperationException(
            $"'{targetsPath}' does not have the targets key that {current.Version}.root.json names. Copy from the server the root documents that '{keys}' does not "
            + "have, and then this key. If the server does not have it, create another one with --new-targets-key.");
        using var nextRoot = newRootKey ? TufSigningKey.Create() : null;
        var expires = clock.GetUtcNow() + RootLifetime;
        var content = nextRoot is null
            ? TufDocuments.SignRoot(version, expires, (root.Id, root.PublicKey), (targets.Id, targets.PublicKey), root)
            : TufDocuments.SignRoot(version, expires, (nextRoot.Id, nextRoot.PublicKey), (targets.Id, targets.PublicKey), root, nextRoot);
        roots.Add(version, content);
        var fingerprint = RegistryTrust.Verify(roots).Fingerprint;

        // Everything is on the disk before a file takes its name, so a full disk or a missing permission leaves the keys that work.
        // The document is the first one that is written and the last one that takes its name: '.new' says that a renewal stopped.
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
        output.WriteLine($"Copy {(newTargetsKey ? $"{name} and {RegistryTrust.TargetsKeyFile}" : name)} to the server's keys directory and restart the server.");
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
        // The key of the targets can be only on the server.
        if (File.Exists(path))
        {
            File.Move(path, path + ".old", overwrite: true);
        }

        File.Move(path + ".new", path);
    }

    /// <summary>Gives its name again to a key that a renewal had already replaced when it stopped.</summary>
    private static void RestoreReplaced(string path, TufRoleDefinition role)
    {
        // The one of an earlier renewal must not replace the key in use.
        using var old = LoadNamed(path + ".old", role);
        if (old is not null)
        {
            File.Move(path + ".old", path, overwrite: true);
        }
    }

    /// <summary>Loads a key, or returns <see langword="null"/> when there is none or the role does not name it.</summary>
    private static TufSigningKey? LoadNamed(string path, TufRoleDefinition role)
    {
        var key = File.Exists(path) ? TufSigningKey.Load(path) : null;
        if (key is null || role.KeyIds.Contains(key.Id, StringComparer.Ordinal))
        {
            return key;
        }

        key.Dispose();
        return null;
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
