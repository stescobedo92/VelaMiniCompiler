using Vela.Core.Source;

namespace Vela.Backend;

/// <summary>Discovers the compilation units owned by a manifest. Standalone files do not use discovery.</summary>
public static class VelaProjectSources
{
    /// <summary>Reads source dependencies before application units. Only the root contributes tests.</summary>
    public static IReadOnlyList<VelaSourceDocument> Read(VelaPackageGraph graph, bool includeTests = false)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var result = new List<VelaSourceDocument>();
        foreach (var dependency in graph.BuildOrder)
        {
            if (dependency.Kind == VelaPackageKind.SourceLibrary && !ReferenceEquals(dependency, graph.Root))
            {
                result.AddRange(ReadPackage(dependency, dependency.Name));
            }
        }

        result.AddRange(ReadPackage(graph.Root, includeTests: includeTests));
        return result;
    }

    /// <summary>Reads the entry point last to preserve the package identity used by diagnostics and publishing.</summary>
    public static IReadOnlyList<VelaSourceDocument> ReadPackage(
        VelaPackageManifest manifest, string? packageName = null, bool includeTests = false)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var entry = manifest.EntryPointPath;
        var files = Discover(Path.Combine(manifest.RootDirectory, "src"));
        if (includeTests)
        {
            files = files.Concat(Discover(Path.Combine(manifest.RootDirectory, "tests")));
        }

        var paths = files.Order(StringComparer.Ordinal).ToList();
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        if (!paths.Contains(entry, comparer))
        {
            throw new VelaPackageException($"Missing package entry point or unsupported link '{entry}'.");
        }

        return paths.Where(path => !comparer.Equals(path, entry))
            .Append(entry)
            .Select(path => new VelaSourceDocument(new SourceText(File.ReadAllText(path), path), packageName))
            .ToArray();
    }

    private static IEnumerable<string> Discover(string root)
    {
        if (!Directory.Exists(root))
        {
            yield break;
        }

        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        while (pending.TryPop(out var directory))
        {
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0 ||
                File.Exists(Path.Combine(directory.FullName, "vela.toml")))
            {
                continue;
            }

            foreach (var item in directory.EnumerateFileSystemInfos())
            {
                if (item.Name.StartsWith('.') || (item.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                if (item is DirectoryInfo child)
                {
                    if (child.Name is not ("bin" or "obj" or "target" or "artifacts"))
                    {
                        pending.Push(child);
                    }
                }
                else if (item.Extension.Equals(".vela", StringComparison.Ordinal))
                {
                    yield return item.FullName;
                }
            }
        }
    }
}
