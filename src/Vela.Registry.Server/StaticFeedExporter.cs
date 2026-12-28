using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Vela.Packages;

namespace Vela.Registry.Server;

/// <summary>
/// Writes a read-only registry as plain files for any static web server, such as GitHub Pages. The documents are the ones
/// the server answers for the same paths, so the client needs no special case.
/// </summary>
internal static class StaticFeedExporter
{
    private const string IndexFile = "index.json";
    private const string SearchFile = "search.json";
    private const string TufDirectory = "tuf";

    /// <summary>Exports every <c>.vpkg</c> below a directory. Nothing is written when one of them is invalid.</summary>
    /// <param name="packagesDirectory">The archives, searched recursively.</param>
    /// <param name="outputDirectory">A new or empty directory, or a previous export, which is replaced.</param>
    /// <param name="publicUrl">The URL of the folder that will hold <c>index.json</c>.</param>
    /// <param name="keysDirectory">The keys directory of <c>init-trust</c>, or <see langword="null"/> for an unsigned feed.</param>
    /// <param name="lifetime">How long clients accept the signature.</param>
    /// <param name="clock">The current time.</param>
    /// <param name="output">Receives a summary.</param>
    public static void Export(
        string packagesDirectory, string outputDirectory, string publicUrl, string? keysDirectory, TimeSpan lifetime, TimeProvider clock, TextWriter output)
    {
        var baseUrl = ReadPublicUrl(publicUrl);
        outputDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
        EnsureReplaceable(outputDirectory);
        var now = clock.GetUtcNow();
        using var trust = keysDirectory is null ? null : RegistryTrust.Load(Path.GetFullPath(keysDirectory), Path.Combine(outputDirectory, TufDirectory), now);
        if (trust is not null && trust.Root.Expires < now + lifetime)
        {
            lifetime = trust.Root.Expires - now;
        }

        // A sibling directory is on the same volume, so the finished feed replaces the old one with two renames.
        var staging = $"{outputDirectory}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(staging);
            var targets = WritePackages(packagesDirectory, staging, baseUrl);
            var resources = new List<ServiceResource>
            {
                new(baseUrl, "PackageBaseAddress/3.0.0"),
                new(baseUrl + SearchFile, "SearchDocument/1.0.0")
            };
            if (trust is not null)
            {
                var tuf = Path.Combine(staging, TufDirectory);
                trust.PublishRoots(tuf);
                File.WriteAllBytes(Path.Combine(tuf, "root.json"), trust.Roots[trust.Root.Version]);
                File.WriteAllBytes(
                    Path.Combine(tuf, "targets.json"),
                    TargetsDocument.Sign(targets, TargetsPublisher.VersionAt(now), now + lifetime, trust.TargetsKey).Content.Span);
                resources.Insert(1, new ServiceResource(baseUrl + TufDirectory + "/", "TufRepository/1.0.0"));
            }

            Write(Path.Combine(staging, IndexFile), new ServiceIndex("3.0.0", resources), RegistryJsonContext.Default.ServiceIndex);
            Replace(outputDirectory, staging);
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{targets.Count} package versions exported to '{outputDirectory}' for {baseUrl}{IndexFile}"));
            output.WriteLine(trust is null
                ? "The feed is UNSIGNED: clients refuse it unless they set VELA_ALLOW_UNSIGNED=1. Pass --keys to sign it."
                : $"Signed until {now + lifetime:yyyy-MM-dd}; export again before that. Root fingerprint: {trust.Root.Fingerprint}");
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, recursive: true);
            }
        }
    }

    private static List<SignedTarget> WritePackages(string packagesDirectory, string staging, string baseUrl)
    {
        var packages = new SortedDictionary<string, SortedDictionary<SemVer, VelaPackageKind>>(StringComparer.Ordinal);
        var targets = new List<SignedTarget>();
        foreach (var path in Directory.EnumerateFiles(packagesDirectory, "*.vpkg", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            VelaInspectedPackage package;
            try
            {
                var size = new FileInfo(path).Length;
                package = size <= RegistrySettings.DefaultMaxPackageBytes
                    ? PackagePublisher.Inspect(
                        path, RegistrySettings.DefaultMaxExpandedBytes, RegistrySettings.DefaultMaxArchiveEntries, legacyArchive: false, baseUrl + IndexFile)
                    : throw RegistryProblem.InvalidPackage($"The archive is larger than {RegistrySettings.DefaultMaxPackageBytes} bytes.");
            }
            catch (RegistryProblem problem)
            {
                throw new InvalidOperationException($"'{path}': {problem.Message}", problem);
            }

            var (name, version) = (package.Manifest.Name, package.Manifest.Version);
            if (!packages.TryGetValue(name, out var versions))
            {
                packages.Add(name, versions = []);
            }

            if (!versions.TryAdd(SemVer.Parse(version), package.Manifest.Kind))
            {
                throw new InvalidOperationException($"'{path}': '{name}' {version} is in the directory twice.");
            }

            var directory = Path.Combine(staging, "packages", name, version);
            Directory.CreateDirectory(directory);
            var archive = Path.Combine(directory, "package.vlpkg");
            File.Copy(path, archive);
            using (var content = File.OpenRead(archive))
            {
                targets.Add(new SignedTarget(name, version, content.Length, Convert.ToHexStringLower(SHA256.HashData(content)), Listed: true));
            }

            Write(
                Path.Combine(directory, "manifest.json"),
                new RestoreManifest(name, version, package.Manifest.Kind.ToString(), package.Dependencies
                    .OrderBy(static dependency => dependency.Key, StringComparer.Ordinal)
                    .ToDictionary(static dependency => dependency.Key, static dependency => dependency.Value.VersionRange!)),
                RegistryJsonContext.Default.RestoreManifest);
        }

        var results = new List<RestoreSearchResult>(packages.Count);
        foreach (var (name, versions) in packages)
        {
            string[] ascending = [.. versions.Keys.Select(static version => version.ToString())];
            Write(Path.Combine(staging, "packages", name, IndexFile), new RestoreIndex(name, ascending), RegistryJsonContext.Default.RestoreIndex);
            var newest = versions.Keys.LastOrDefault(static version => !version.IsPrerelease) ?? versions.Keys.Last();
            results.Add(new RestoreSearchResult(name, newest.ToString(), versions[newest].ToString(), [.. ascending.Reverse()]));
        }

        Write(Path.Combine(staging, SearchFile), new RestoreSearchPage(results.Count, results), RegistryJsonContext.Default.RestoreSearchPage);
        targets.Sort(static (left, right) => string.CompareOrdinal(left.Path, right.Path));
        return targets;
    }

    private static string ReadPublicUrl(string text)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out var url) || url.Query.Length != 0 || url.Fragment.Length != 0 || url.UserInfo.Length != 0
            || (url.Scheme != Uri.UriSchemeHttps && !(url.Scheme == Uri.UriSchemeHttp && url.IsLoopback)))
        {
            throw new ArgumentException("--public-url must be the https URL of the folder that will hold index.json.");
        }

        var path = url.GetLeftPart(UriPartial.Path);
        return path.EndsWith('/') ? path
            : path.EndsWith("/" + IndexFile, StringComparison.Ordinal) ? path[..^IndexFile.Length]
            : path + "/";
    }

    // The directory is deleted when the new feed is ready, so it must not be a directory with anything else.
    private static void EnsureReplaceable(string directory)
    {
        if (File.Exists(directory))
        {
            throw new InvalidOperationException($"'{directory}' is a file.");
        }

        if (!Directory.Exists(directory) || !Directory.EnumerateFileSystemEntries(directory).Any())
        {
            return;
        }

        string[] known = [IndexFile, SearchFile, "packages", TufDirectory];
        var unknown = Directory.EnumerateFileSystemEntries(directory).Select(Path.GetFileName).FirstOrDefault(name => !known.Contains(name, StringComparer.Ordinal));
        if (unknown is not null || !File.Exists(Path.Combine(directory, IndexFile)) || !File.Exists(Path.Combine(directory, SearchFile)))
        {
            throw new InvalidOperationException(
                $"'{directory}' is not empty and is not a previous export{(unknown is null ? string.Empty : $" ('{unknown}')")}. Choose another directory.");
        }
    }

    private static void Replace(string directory, string staging)
    {
        if (!Directory.Exists(directory))
        {
            Directory.Move(staging, directory);
            return;
        }

        var previous = $"{directory}.{Guid.NewGuid():N}.old";
        Directory.Move(directory, previous);
        Directory.Move(staging, directory);
        Directory.Delete(previous, recursive: true);
    }

    private static void Write<T>(string path, T value, JsonTypeInfo<T> type) => File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(value, type));
}
