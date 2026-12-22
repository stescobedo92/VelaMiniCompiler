using System.Security.Cryptography;

namespace Vela.Backend;

/// <summary>Track content owned by one web output directory across SDK versions and publication modes.</summary>
internal sealed class VelaBrowserAssets(string outputDirectory, string stamp)
{
    private readonly Dictionary<string, string> _previous = VelaBuildCache.ReadStamp(stamp);
    private readonly Dictionary<string, string> _current = new(StringComparer.Ordinal);

    // Validate destinations before staging anything. A user-edited page or bundle is never replaced.
    internal string? Check(string sourceDirectory)
    {
        foreach (var source in Directory.EnumerateFiles(sourceDirectory, "*", SearchOption.AllDirectories).Where(VelaBuildService.IsRuntimeArtifact))
        {
            var relative = Path.GetRelativePath(sourceDirectory, source);
            if (relative.AsSpan().ContainsAny('=', '\r', '\n'))
            {
                return relative;
            }

            var destination = Path.Combine(outputDirectory, relative);
            var parent = Path.GetDirectoryName(relative);
            while (!string.IsNullOrEmpty(parent))
            {
                var directory = new DirectoryInfo(Path.Combine(outputDirectory, parent));
                if (directory.LinkTarget is not null || (directory.Exists && directory.Attributes.HasFlag(FileAttributes.ReparsePoint)))
                {
                    return relative;
                }

                parent = Path.GetDirectoryName(parent);
            }

            var existing = new FileInfo(destination);
            if (existing.LinkTarget is not null || Directory.Exists(destination) ||
                (existing.Exists && existing.Attributes.HasFlag(FileAttributes.ReparsePoint)))
            {
                return relative;
            }

            var digest = Digest(source);
            if (existing.Exists)
            {
                var actual = Digest(destination);
                if (actual != digest && actual != _previous.GetValueOrDefault(relative))
                {
                    return relative;
                }
            }

            _current.Add(relative, digest);
        }

        return null;
    }

    internal void Complete()
    {
        // Enumerate actual siblings without interpreting stamp keys as paths. Only the SDK's flat
        // framework directory contains fingerprinted assets that change names between builds.
        var framework = new DirectoryInfo(Path.Combine(outputDirectory, "_framework"));
        if (framework.Exists && !framework.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            foreach (var file in framework.EnumerateFiles())
            {
                var relative = Path.Combine("_framework", file.Name);
                if (!_current.ContainsKey(relative) && _previous.TryGetValue(relative, out var expected) &&
                    !file.Attributes.HasFlag(FileAttributes.ReparsePoint) && Digest(file.FullName) == expected)
                {
                    file.Delete();
                }
            }
        }

        VelaBuildCache.WriteStamp(stamp, _current);
    }

    private static string Digest(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
