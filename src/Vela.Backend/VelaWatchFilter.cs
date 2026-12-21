namespace Vela.Backend;

/// <summary>Decides which file-system changes should trigger another <c>vela watch</c> run.</summary>
public static class VelaWatchFilter
{
    private static readonly string[] IgnoredSegments = ["bin", "obj", ".vela", ".git", "target", "artifacts", "coverage"];

    /// <summary>
    /// Returns whether <paramref name="path"/> is a Vela source or manifest file outside generated output.
    /// Lockfiles are deliberately excluded: resolving a graph rewrites them and would retrigger the watcher.
    /// </summary>
    public static bool IsRelevant(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var extension = Path.GetExtension(path);
        if (!extension.Equals(".vela", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(Path.GetFileName(path), "vela.toml", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var segments = path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        return segments.All(segment => !IgnoredSegments.Contains(segment, StringComparer.OrdinalIgnoreCase));
    }
}
