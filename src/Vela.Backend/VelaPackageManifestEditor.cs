using System.Text;
using System.Text.RegularExpressions;

namespace Vela.Backend;

/// <summary>
/// Edits the <c>[dependencies]</c> section of a <c>vela.toml</c> manifest line by line, preserving every
/// other line (comments included) byte for byte apart from line-ending normalization on edited files.
/// </summary>
public static class VelaPackageManifestEditor
{
    /// <summary>
    /// Adds or updates a registry dependency. A dependency already declared with a local path is rejected.
    /// </summary>
    /// <returns><see langword="true"/> when the manifest changed.</returns>
    public static bool AddOrUpdateRegistryDependency(string packagePath, string name, string versionRange, string? source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(versionRange);
        var manifestPath = ResolveManifestPath(packagePath);
        var before = VelaPackageResolver.LoadManifest(manifestPath);
        var existing = before.Dependencies.FirstOrDefault(dependency => string.Equals(dependency.Name, name, StringComparison.Ordinal));
        if (existing is { VersionRange: null })
        {
            throw new VelaPackageException($"Dependency '{name}' in '{manifestPath}' is declared with a local path; remove it before adding a registry dependency.");
        }

        if (existing is not null
            && string.Equals(existing.VersionRange, versionRange, StringComparison.Ordinal)
            && string.Equals(existing.Source, source, StringComparison.Ordinal))
        {
            return false;
        }

        var declaration = FormatRegistryDependency(name, versionRange, source);
        return EditLines(manifestPath, lines =>
        {
            var index = FindDependencyLine(lines, name);
            if (index >= 0)
            {
                lines[index] = LeadingWhitespace(lines[index]) + declaration;
                return true;
            }

            InsertDependency(lines, declaration);
            return true;
        });
    }

    /// <summary>Removes one dependency declaration (local or registry) by name.</summary>
    /// <returns><see langword="true"/> when a declaration was removed.</returns>
    public static bool RemoveDependency(string packagePath, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var manifestPath = ResolveManifestPath(packagePath);
        var before = VelaPackageResolver.LoadManifest(manifestPath);
        if (before.Dependencies.All(dependency => !string.Equals(dependency.Name, name, StringComparison.Ordinal)))
        {
            return false;
        }

        return EditLines(manifestPath, lines =>
        {
            var index = FindDependencyLine(lines, name);
            if (index < 0)
            {
                return false;
            }

            lines.RemoveAt(index);
            return true;
        });
    }

    private static string FormatRegistryDependency(string name, string versionRange, string? source)
    {
        var sourcePart = source is null ? string.Empty : $", source = \"{EscapeTomlString(source)}\"";
        return $"{name} = {{ version = \"{EscapeTomlString(versionRange)}\"{sourcePart} }}";
    }

    private static string EscapeTomlString(string value) => value
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("\"", "\\\"", StringComparison.Ordinal);

    private static bool EditLines(string manifestPath, Func<List<string>, bool> mutate)
    {
        var originalBytes = File.ReadAllBytes(manifestPath);
        var hasBom = originalBytes.AsSpan().StartsWith("\uFEFF"u8);
        var text = Encoding.UTF8.GetString(originalBytes.AsSpan(hasBom ? 3 : 0));
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = text.ReplaceLineEndings("\n").Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        if (!mutate(lines))
        {
            return false;
        }

        var updated = string.Join(newline, lines) + newline;
        File.WriteAllText(manifestPath, updated, new UTF8Encoding(encoderShouldEmitUTF8Identifier: hasBom));
        try
        {
            _ = VelaPackageResolver.LoadManifest(manifestPath);
        }
        catch (VelaPackageException)
        {
            File.WriteAllBytes(manifestPath, originalBytes);
            throw;
        }

        return true;
    }

    private static int FindDependencyLine(List<string> lines, string name)
    {
        var inDependencies = false;
        var declaration = new Regex($"^\\s*{Regex.Escape(name)}\\s*=", RegexOptions.CultureInvariant);
        for (var index = 0; index < lines.Count; index++)
        {
            var trimmed = lines[index].Trim();
            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                inDependencies = string.Equals(trimmed[1..^1].Trim(), "dependencies", StringComparison.Ordinal);
                continue;
            }

            if (inDependencies && declaration.IsMatch(lines[index]))
            {
                return index;
            }
        }

        return -1;
    }

    private static void InsertDependency(List<string> lines, string declaration)
    {
        var headerIndex = -1;
        var nextHeaderIndex = lines.Count;
        for (var index = 0; index < lines.Count; index++)
        {
            var trimmed = lines[index].Trim();
            if (!trimmed.StartsWith('[') || !trimmed.EndsWith(']'))
            {
                continue;
            }

            if (string.Equals(trimmed[1..^1].Trim(), "dependencies", StringComparison.Ordinal))
            {
                headerIndex = index;
            }
            else if (headerIndex >= 0)
            {
                nextHeaderIndex = index;
                break;
            }
        }

        if (headerIndex < 0)
        {
            if (lines.Count > 0 && lines[^1].Trim().Length > 0)
            {
                lines.Add(string.Empty);
            }

            lines.Add("[dependencies]");
            lines.Add(declaration);
            return;
        }

        var insertAt = headerIndex + 1;
        for (var index = headerIndex + 1; index < nextHeaderIndex; index++)
        {
            if (lines[index].Trim().Length > 0)
            {
                insertAt = index + 1;
            }
        }

        lines.Insert(insertAt, declaration);
    }

    private static string LeadingWhitespace(string line)
    {
        var length = 0;
        while (length < line.Length && char.IsWhiteSpace(line[length]))
        {
            length++;
        }

        return line[..length];
    }

    private static string ResolveManifestPath(string packagePath)
    {
        var fullPath = Path.GetFullPath(packagePath);
        var manifestPath = Directory.Exists(fullPath) ? Path.Combine(fullPath, "vela.toml") : fullPath;
        if (!File.Exists(manifestPath) || !string.Equals(Path.GetFileName(manifestPath), "vela.toml", StringComparison.OrdinalIgnoreCase))
        {
            throw new VelaPackageException($"Vela manifest '{manifestPath}' was not found.");
        }

        return manifestPath;
    }
}
