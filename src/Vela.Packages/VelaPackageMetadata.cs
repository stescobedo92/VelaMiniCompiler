using System.Buffers;

namespace Vela.Packages;

/// <summary>Optional descriptive <c>[package]</c> keys shown by a registry gallery.</summary>
public sealed record VelaPackageMetadata
{
    /// <summary>The largest accepted icon, in bytes.</summary>
    public const int MaxIconBytes = 128 * 1024;

    /// <summary>The largest accepted readme, in bytes.</summary>
    public const int MaxReadmeBytes = 512 * 1024;

    private const int MaxListItems = 20;

    private static readonly SearchValues<char> LicenseCharacters =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789.+-() ");

    private static readonly SearchValues<char> TagCharacters = SearchValues.Create("abcdefghijklmnopqrstuvwxyz0123456789.+#_-");

    /// <summary>Metadata without any optional key.</summary>
    public static VelaPackageMetadata Empty { get; } = new();

    /// <summary>Gets the display title.</summary>
    public string? Title { get; init; }

    /// <summary>Gets a one-sentence summary.</summary>
    public string? Summary { get; init; }

    /// <summary>Gets the longer description.</summary>
    public string? Description { get; init; }

    /// <summary>Gets the author names.</summary>
    public IReadOnlyList<string> Authors { get; init; } = [];

    /// <summary>Gets the SPDX license expression.</summary>
    public string? License { get; init; }

    /// <summary>Gets the lower-case tags.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>Gets the project web page.</summary>
    public string? ProjectUrl { get; init; }

    /// <summary>Gets the source repository.</summary>
    public string? RepositoryUrl { get; init; }

    /// <summary>Gets the package-relative readme path when declared explicitly.</summary>
    public string? Readme { get; init; }

    /// <summary>Gets the package-relative PNG icon path.</summary>
    public string? Icon { get; init; }

    /// <summary>Gets what changed in this version.</summary>
    public string? ReleaseNotes { get; init; }

    /// <summary>Gets the supported platforms; empty means every platform.</summary>
    public IReadOnlyList<string> Targets { get; init; } = [];

    /// <summary>Reads and validates the optional keys among the <c>[package]</c> values.</summary>
    /// <exception cref="InvalidDataException">A value is too long or malformed.</exception>
    public static VelaPackageMetadata FromValues(IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var license = Text(values, "license", 128);
        if (license is not null && license.AsSpan().ContainsAnyExcept(LicenseCharacters))
        {
            throw new InvalidDataException("[package].license must be an SPDX expression such as MIT or Apache-2.0.");
        }

        return new VelaPackageMetadata
        {
            Title = Text(values, "title", 128),
            Summary = Text(values, "summary", 300),
            Description = Text(values, "description", 4000),
            Authors = List(values, "authors", 128, lower: false),
            License = license,
            Tags = List(values, "tags", 40, lower: true),
            ProjectUrl = Url(values, "project_url"),
            RepositoryUrl = Url(values, "repository_url"),
            Readme = RelativePath(values, "readme"),
            Icon = RelativePath(values, "icon"),
            ReleaseNotes = Text(values, "release_notes", 8000),
            Targets = List(values, "targets", 40, lower: true)
        };
    }

    private static string? Text(IReadOnlyDictionary<string, string> values, string key, int maxLength)
    {
        if (!values.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        value = value.Trim();
        if (value.Length > maxLength)
        {
            throw new InvalidDataException($"[package].{key} is longer than {maxLength} characters.");
        }

        return value.Any(static character => char.IsControl(character) && character is not ('\n' or '\r' or '\t'))
            ? throw new InvalidDataException($"[package].{key} contains control characters.")
            : value;
    }

    private static string[] List(IReadOnlyDictionary<string, string> values, string key, int maxLength, bool lower)
    {
        if (Text(values, key, 4000) is not { } text)
        {
            return [];
        }

        var items = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(item => lower ? item.ToLowerInvariant() : item)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (items.Length > MaxListItems || items.Any(item => item.Length > maxLength))
        {
            throw new InvalidDataException($"[package].{key} accepts at most {MaxListItems} values of {maxLength} characters.");
        }

        return lower && items.Any(static item => item.AsSpan().ContainsAnyExcept(TagCharacters))
            ? throw new InvalidDataException($"[package].{key} values use only letters, digits, '.', '+', '#', '_' and '-'.")
            : items;
    }

    // Galleries render these as links, so only web schemes are accepted ("javascript:" would run in the page).
    private static string? Url(IReadOnlyDictionary<string, string> values, string key)
    {
        if (Text(values, key, 512) is not { } text)
        {
            return null;
        }

        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            ? uri.AbsoluteUri
            : throw new InvalidDataException($"[package].{key} must be an absolute http or https URL.");
    }

    private static string? RelativePath(IReadOnlyDictionary<string, string> values, string key)
    {
        if (Text(values, key, 512)?.Replace('\\', '/') is not { } path)
        {
            return null;
        }

        try
        {
            VelaDependencyArchive.ValidateRelativePath(path);
            return path;
        }
        catch (VelaDependencyArchiveException)
        {
            throw new InvalidDataException($"[package].{key} must be a relative path inside the package.");
        }
    }
}
