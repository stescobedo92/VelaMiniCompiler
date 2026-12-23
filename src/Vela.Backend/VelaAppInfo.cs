using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Vela.Backend;

/// <summary>What a platform shows about an application before it runs. It comes from the <c>.app.json</c> file.</summary>
/// <param name="Id">A lowercase name with dots, such as <c>org.example.tasks</c>. It identifies the application and its stored data.</param>
/// <param name="Title">The name under the icon.</param>
/// <param name="Version">Three numbers, such as <c>1.4.0</c>.</param>
/// <param name="Color">The main color, such as <c>#2456c8</c>.</param>
/// <param name="Language">The language of the texts, such as <c>es</c>.</param>
/// <param name="Icon">A square PNG image, or <see langword="null"/> for an icon in the main color.</param>
public sealed record VelaAppInfo(string Id, string Title, string Version, string Color, string Language, byte[]? Icon)
{
    /// <summary>The color of an application that chooses none.</summary>
    public const string DefaultColor = "#2456c8";

    private const int MaxIconBytes = 4 * 1024 * 1024;
    private const long MaxAssetBytes = 100 * 1024 * 1024;

    /// <summary>The images of the application: their address in the program, such as <c>images/logo.png</c>, and their file.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Assets { get; init; } = [];

    /// <summary>The folder of the description, from which the addresses of the images start.</summary>
    internal string? Folder { get; init; }

    internal bool IsSpanish => Language.StartsWith("es", StringComparison.OrdinalIgnoreCase);

    /// <summary>What a screen reader says about the button to go back.</summary>
    internal string BackLabel => IsSpanish ? "Volver" : "Back";

    /// <summary>A number that grows with <see cref="Version"/>, as application stores require.</summary>
    public int VersionCode
    {
        get
        {
            var parts = Version.Split('.');
            return (Number(parts[0]) * 1_000_000) + (Number(parts[1]) * 1_000) + Number(parts[2]);
        }
    }

    /// <summary>Copies the images to a published application.</summary>
    internal void CopyFiles(string directory)
    {
        foreach (var (name, path) in Assets)
        {
            var target = Path.Combine(directory, name);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(path, target, overwrite: true);
        }
    }

    /// <summary>A text that changes when an image changes.</summary>
    internal string FilesFingerprint()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (name, path) in Assets)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(name));
            using var file = File.OpenRead(path);
            hash.AppendData(SHA256.HashData(file));
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>Describes an application that has no <c>.app.json</c> file.</summary>
    public static VelaAppInfo Default(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var id = string.Concat(name.ToLowerInvariant().Select(static c => char.IsAsciiLetterOrDigit(c) ? c : '_'));
        return new VelaAppInfo("org.vela." + (char.IsAsciiLetter(id[0]) ? id : "app_" + id), name, "1.0.0", DefaultColor, "en", null);
    }

    /// <summary>Reads the description of an application, or the default one when the file does not exist.</summary>
    /// <param name="path">The <c>.app.json</c> file. The icon is relative to it.</param>
    /// <param name="name">The title of an application that has none.</param>
    /// <exception cref="InvalidDataException">The description is not valid.</exception>
    public static VelaAppInfo Read(string path, string name)
    {
        var info = Default(name);
        if (!File.Exists(path))
        {
            return info;
        }

        info = info with { Folder = Path.GetDirectoryName(Path.GetFullPath(path)) };
        using var document = Parse(path);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw Invalid(path, "It must be an object.");
        }

        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.String)
            {
                throw Invalid(path, $"'{property.Name}' must be a text.");
            }

            var value = property.Value.GetString()!;
            info = property.Name switch
            {
                "id" => IsId(value) ? info with { Id = value } : throw Invalid(path, "'id' must be a lowercase name with dots, such as org.example.tasks."),
                "title" => !string.IsNullOrWhiteSpace(value) && value.Length <= 36 && !value.Any(char.IsControl)
                    ? info with { Title = value } : throw Invalid(path, "'title' must have between 1 and 36 characters in one line."),
                "version" => IsVersion(value) ? info with { Version = value } : throw Invalid(path, "'version' must be three numbers from 0 to 999, such as 1.4.0."),
                "color" => value.Length == 7 && value[0] == '#' && value.AsSpan(1).IndexOfAnyExcept(Hexadecimal) < 0
                    ? info with { Color = value.ToLowerInvariant() } : throw Invalid(path, "'color' must have the form #2456c8."),
                "language" => value.Length is >= 2 and <= 35 && value.All(static c => char.IsAsciiLetterOrDigit(c) || c == '-')
                    ? info with { Language = value } : throw Invalid(path, "'language' must be a language code such as en or es-PE."),
                "icon" => info with { Icon = ReadIcon(path, value) },
                "assets" => info with { Assets = ReadAssets(path, value) },
                _ => throw Invalid(path, $"There is no setting '{property.Name}'. The settings are id, title, version, color, language, icon and assets.")
            };
        }

        return info;
    }

    private static readonly System.Buffers.SearchValues<char> Hexadecimal = System.Buffers.SearchValues.Create("0123456789abcdefABCDEF");

    private static JsonDocument Parse(string path)
    {
        try
        {
            return JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { AllowDuplicateProperties = false });
        }
        catch (JsonException exception)
        {
            throw Invalid(path, exception.Message);
        }
    }

    private static byte[] ReadIcon(string path, string name)
    {
        var file = Inside(path, name);
        if (!File.Exists(file))
        {
            throw Invalid(path, $"The icon '{name}' must be a file next to it or in a folder below.");
        }

        if (new FileInfo(file).Length > MaxIconBytes)
        {
            throw Invalid(path, "The icon can have 4 MB at most.");
        }

        var bytes = File.ReadAllBytes(file);
        ReadOnlySpan<byte> start = [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10];
        if (bytes.Length < 33 || !bytes.AsSpan().StartsWith(start)
            || BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16)) is var width && width != BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20))
            || width is < 512 or > 2048)
        {
            throw Invalid(path, "The icon must be a square PNG image with a side from 512 to 2048 pixels.");
        }

        return bytes;
    }

    /// <summary>The names are addresses in a page and files in an Android package, so they have only simple characters.</summary>
    private static KeyValuePair<string, string>[] ReadAssets(string path, string name)
    {
        var folder = Inside(path, name);
        if (!Directory.Exists(folder))
        {
            throw Invalid(path, $"The folder '{name}' of 'assets' must be below the folder of this file.");
        }

        var root = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var files = Directory.EnumerateFiles(folder, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint
        }).Select(file => KeyValuePair.Create(Path.GetRelativePath(root, file).Replace('\\', '/'), file)).OrderBy(static file => file.Key, StringComparer.Ordinal).ToArray();
        foreach (var (address, _) in files)
        {
            if (address.StartsWith('_') || address.Any(static c => !char.IsAsciiLetterOrDigit(c) && c is not ('/' or '.' or '-' or '_')))
            {
                throw Invalid(path, $"The name '{address}' in 'assets' can only have letters from a to z, digits, dots, hyphens and underscores, and the folder cannot start with an underscore.");
            }
        }

        return files.Sum(static file => new FileInfo(file.Value).Length) <= MaxAssetBytes ? files : throw Invalid(path, "The files of 'assets' can have 100 MB at most.");
    }

    /// <summary>Returns the full path of <paramref name="name"/>, or an empty one when it is not below the folder of the description.</summary>
    private static string Inside(string path, string name)
    {
        var directory = Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(Path.GetFullPath(path))!) + Path.DirectorySeparatorChar;
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(directory, name)));
        return full.StartsWith(directory, StringComparison.Ordinal) ? full : "";
    }

    private static bool IsId(string id) => id.Length <= 128 && id.Contains('.', StringComparison.Ordinal)
        && id.Split('.').All(static part => part.Length > 0 && char.IsAsciiLetterLower(part[0])
            && part.All(static c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_'));

    private static bool IsVersion(string version) => version.Split('.') is { Length: 3 } parts
        && parts.All(static part => part.Length is >= 1 and <= 3 && part.All(char.IsAsciiDigit));

    private static int Number(string text) => int.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);

    private static InvalidDataException Invalid(string path, string reason) => new($"{Path.GetFileName(path)} is not valid. {reason}");
}
