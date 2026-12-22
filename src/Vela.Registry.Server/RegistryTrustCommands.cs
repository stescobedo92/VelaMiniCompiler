using System.Globalization;
using Vela.Packages.Tuf;

namespace Vela.Registry.Server;

/// <summary>Creates and renews the trust root on the operator's own computer.</summary>
internal static class RegistryTrustCommands
{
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
        root.Save(Path.Combine(offline, "root.key.pem"));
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

    public static void Renew(string directory, bool newTargetsKey, TimeProvider clock, TextWriter output)
    {
        var (offline, keys) = Paths(directory);
        var roots = new Dictionary<int, byte[]>();
        RegistryTrust.ReadRoots(keys, roots);
        var current = RegistryTrust.Verify(roots);
        using var root = TufSigningKey.Load(Path.Combine(offline, "root.key.pem"));
        if (!current.Signed.Roles[TufVerifier.RootRole].KeyIds.Contains(root.Id, StringComparer.Ordinal))
        {
            throw new InvalidOperationException("The offline key is not the root key of this registry.");
        }

        var targetsPath = Path.Combine(keys, RegistryTrust.TargetsKeyFile);
        using var targets = newTargetsKey ? TufSigningKey.Create() : TufSigningKey.Load(targetsPath);
        var version = current.Version + 1;
        var expires = clock.GetUtcNow() + RootLifetime;
        var content = TufDocuments.SignRoot(version, expires, (root.Id, root.PublicKey), (targets.Id, targets.PublicKey), root);
        roots.Add(version, content);
        var fingerprint = RegistryTrust.Verify(roots).Fingerprint;
        if (newTargetsKey)
        {
            File.Move(targetsPath, targetsPath + ".old", overwrite: true);
            targets.Save(targetsPath);
        }

        var name = version.ToString(CultureInfo.InvariantCulture) + ".root.json";
        File.WriteAllBytes(Path.Combine(keys, name), content);
        output.WriteLine($"{name} created, valid until {expires:yyyy-MM-dd}. Fingerprint for new clients: {fingerprint}");
        output.WriteLine($"Copy {(newTargetsKey ? name + " and " + RegistryTrust.TargetsKeyFile : name)} to the server's keys directory and restart the server.");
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
