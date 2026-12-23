using System.Text.Json.Serialization;

namespace Vela.Packages;

/// <summary>Package kind as declared in a manifest.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<VelaPackageKind>))]
public enum VelaPackageKind
{
    /// <summary>Executable application package.</summary>
    Application,

    /// <summary>Native library package.</summary>
    Library,

    /// <summary>Source-linked library package.</summary>
    SourceLibrary
}

/// <summary>Remote or cached package manifest metadata.</summary>
/// <param name="Name">The package name.</param>
/// <param name="Version">The declared version.</param>
/// <param name="Kind">The package kind.</param>
/// <param name="Dependencies">Dependency names and values; see <see cref="VelaPackageDependencySpec"/> for the value forms.</param>
public sealed record VelaPackageManifest(
    string Name,
    string Version,
    VelaPackageKind Kind,
    IReadOnlyDictionary<string, string> Dependencies)
{
    /// <summary>Gets the optional gallery metadata; it is not part of the registry's <c>manifest.json</c>.</summary>
    [JsonIgnore]
    public VelaPackageMetadata Metadata { get; init; } = VelaPackageMetadata.Empty;

    /// <summary>Creates a manifest from a local <c>vela.toml</c> path.</summary>
    public static VelaPackageManifest FromToml(string manifestPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);
        if (!File.Exists(manifestPath))
        {
            throw new FileNotFoundException($"Manifest '{manifestPath}' was not found.", manifestPath);
        }

        using var reader = new StreamReader(manifestPath);
        return Read(reader, manifestPath);
    }

    /// <summary>Reads a manifest from text; <paramref name="description"/> names it in error messages.</summary>
    public static VelaPackageManifest Read(TextReader reader, string description)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var dependencies = new Dictionary<string, string>(StringComparer.Ordinal);
        var section = string.Empty;

        while (reader.ReadLine() is { } rawLine)
        {
            var line = VelaManifestText.StripComment(rawLine).Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (line[0] == '[' && line[^1] == ']')
            {
                section = line[1..^1].Trim();
                continue;
            }

            var equals = line.IndexOf('=');
            if (equals <= 0)
            {
                continue;
            }

            var key = line[..equals].Trim();
            var value = Unquote(line[(equals + 1)..].Trim());
            if (section == "package")
            {
                values[key] = value;
            }
            else if (section == "dependencies")
            {
                dependencies[key] = value;
            }
        }

        if (!values.TryGetValue("name", out var name) || string.IsNullOrWhiteSpace(name))
        {
            throw new InvalidDataException($"Manifest '{description}' is missing [package].name.");
        }

        if (!values.TryGetValue("version", out var version) || string.IsNullOrWhiteSpace(version))
        {
            throw new InvalidDataException($"Manifest '{description}' is missing [package].version.");
        }

        var kind = ParseKind(values.GetValueOrDefault("kind", "application"));
        return new VelaPackageManifest(name, version, kind, dependencies) { Metadata = VelaPackageMetadata.FromValues(values) };
    }

    private static VelaPackageKind ParseKind(string kind) => kind.Trim().ToLowerInvariant() switch
    {
        "application" => VelaPackageKind.Application,
        "library" => VelaPackageKind.Library,
        "source-library" => VelaPackageKind.SourceLibrary,
        _ => throw new InvalidDataException($"Unsupported package kind '{kind}'.")
    };

    private static string Unquote(string value) =>
        VelaManifestText.TryReadString(value, out var text) ? text : value;
}
