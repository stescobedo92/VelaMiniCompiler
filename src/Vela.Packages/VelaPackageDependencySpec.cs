using System.Diagnostics.CodeAnalysis;

namespace Vela.Packages;

/// <summary>One parsed <c>[dependencies]</c> value: a local path, or a version range with an optional source.</summary>
/// <param name="Path">The relative path of a local dependency, or <see langword="null"/>.</param>
/// <param name="VersionRange">The accepted range of a registry dependency, or <see langword="null"/>.</param>
/// <param name="Source">The registry the dependency names explicitly, or <see langword="null"/>.</param>
public sealed record VelaPackageDependencySpec(string? Path, string? VersionRange, string? Source)
{
    private const int MaxRangeLength = 256;

    /// <summary>Parses the text after <c>name =</c>: <c>"1.0.0"</c>, an unquoted range or an inline table.</summary>
    public static bool TryParse(string text, [NotNullWhen(true)] out VelaPackageDependencySpec? spec)
    {
        ArgumentNullException.ThrowIfNull(text);
        spec = null;
        var value = text.AsSpan().Trim();
        if (value.IsEmpty)
        {
            return false;
        }

        if (value[0] != '{')
        {
            var range = value[0] != '"' ? value.ToString() : VelaManifestText.TryReadString(value, out var quoted) ? quoted : null;
            spec = range is null || !IsRange(range) ? null : new VelaPackageDependencySpec(null, range, null);
            return spec is not null;
        }

        if (value[^1] != '}')
        {
            return false;
        }

        string? path = null;
        string? versionRange = null;
        string? source = null;
        value = value[1..^1].Trim();
        while (!value.IsEmpty)
        {
            var equals = value.IndexOf('=');
            if (equals <= 0)
            {
                return false;
            }

            var key = value[..equals].Trim();
            value = value[(equals + 1)..].TrimStart();
            var end = value.IsEmpty || value[0] != '"' ? -1 : value[1..].IndexOf('"');
            if (end < 1 || !VelaManifestText.TryReadString(value[..(end + 2)], out var item))
            {
                return false;
            }

            ref var slot = ref path;
            switch (key)
            {
                case "path": break;
                case "version": slot = ref versionRange; break;
                case "source": slot = ref source; break;
                default: return false;
            }

            if (slot is not null)
            {
                return false;
            }

            slot = item;
            value = value[(end + 2)..].TrimStart();
            if (value.IsEmpty)
            {
                break;
            }

            if (value[0] != ',')
            {
                return false;
            }

            value = value[1..].TrimStart();
        }

        if ((path is null) == (versionRange is null) || (path is not null && source is not null)
            || (versionRange is not null && !IsRange(versionRange)))
        {
            return false;
        }

        spec = new VelaPackageDependencySpec(path, versionRange, source);
        return true;
    }

    // Whoever publishes a package writes its ranges: each one is compared with many versions, and the messages show it.
    internal static bool IsRange(string range) =>
        range.Length <= MaxRangeLength && !string.IsNullOrWhiteSpace(range) && !range.AsSpan().ContainsAnyExceptInRange(' ', '~') && SemVer.IsRange(range);
}
