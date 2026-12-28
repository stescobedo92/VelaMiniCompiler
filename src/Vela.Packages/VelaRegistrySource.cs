using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vela.Packages;

/// <summary>
/// The registry used when neither a command nor a dependency names one. There is no built-in registry: a default that
/// nobody configured would receive the API keys and choose the packages of every user.
/// </summary>
public static class VelaRegistrySource
{
    /// <summary>Environment variable that names the default registry; it takes precedence over the user's setting.</summary>
    public const string Variable = "VELA_REGISTRY_SOURCE";

    private const string SettingName = "registrySource";
    private const long MaxSettingsBytes = 1024 * 1024;

    // It does not repeat the address, which has a secret.
    private const string CredentialsMessage =
        "The address of the registry has a user name or a password. Vela does not send them. Write the address without them.";

    /// <summary>Gets the path of the user's settings file.</summary>
    public static string SettingsPath => Path.Combine(VelaUserDirectory.Location, "config.json");

    /// <summary>Returns the configured default registry, or <see langword="null"/> when there is none.</summary>
    /// <exception cref="VelaRegistryRestoreException">The configured value or the settings file is invalid.</exception>
    public static string? FindDefault()
    {
        if (Environment.GetEnvironmentVariable(Variable)?.Trim() is { Length: > 0 } fromEnvironment)
        {
            return Normalize(fromEnvironment);
        }

        return ReadSettings()?[SettingName] switch
        {
            null => null,
            JsonValue value when value.TryGetValue<string>(out var source) => Normalize(source),
            _ => throw new VelaRegistryRestoreException($"'{SettingName}' in '{SettingsPath}' must be a string.")
        };
    }

    /// <summary>Stores the user's default registry, or removes it with <see langword="null"/>. Other settings are kept.</summary>
    public static void SaveDefault(string? source)
    {
        var settings = ReadSettings() ?? [];
        if (source is null)
        {
            settings.Remove(SettingName);
        }
        else
        {
            settings[SettingName] = Normalize(source);
        }

        var path = SettingsPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var staging = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write))
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
            {
                settings.WriteTo(writer);
            }

            File.Move(staging, path, overwrite: true);
        }
        finally
        {
            File.Delete(staging);
        }
    }

    /// <summary>Turns a registry URL or a directory path into the absolute URL used everywhere else.</summary>
    /// <exception cref="VelaRegistryRestoreException">The value is neither.</exception>
    public static string Normalize(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        source = source.Trim();
        if (source.Length == 0)
        {
            throw new VelaRegistryRestoreException("The registry source is empty. It must be an absolute URL or an existing directory.");
        }

        if (HasCredentials(source))
        {
            throw new VelaRegistryRestoreException(CredentialsMessage);
        }

        if (Uri.TryCreate(source, UriKind.Absolute, out var uri))
        {
            // On Windows "C:\registry" is already an absolute file URI, but only its escaped form survives a round trip.
            return uri.IsFile ? uri.AbsoluteUri
                : uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp ? source
                : throw new VelaRegistryRestoreException($"Registry scheme '{uri.Scheme}' is not supported.");
        }

        return Directory.Exists(source)
            ? new Uri(Path.GetFullPath(source)).AbsoluteUri
            : throw new VelaRegistryRestoreException(
                $"Registry source '{source}' is neither an absolute URL, such as https://HOST/v3/index.json, nor an existing directory.");
    }

    /// <summary>
    /// Returns whether an address has a user name or a password. HTTP requests do not send them, so they would only end in
    /// <c>vela.lock</c>, in error messages and in the settings.
    /// </summary>
    public static bool HasCredentials(string source) =>
        Uri.TryCreate(source, UriKind.Absolute, out var address) && address.UserInfo.Length != 0;

    /// <summary>Returns whether two addresses name the same registry, such as its base URL and its service index.</summary>
    public static bool IsSame(string? left, string? right) =>
        string.Equals(left, right, StringComparison.Ordinal)
        || (Uri.TryCreate(left, UriKind.Absolute, out var first) && Uri.TryCreate(right, UriKind.Absolute, out var second)
            && string.Equals(Tuf.TufTrustStore.NormalizeSource(first), Tuf.TufTrustStore.NormalizeSource(second), StringComparison.Ordinal));

    /// <summary>Reads the address of a registry that a manifest, a setting or an option names.</summary>
    /// <exception cref="VelaRegistryRestoreException">It is not an absolute file, http or https URL.</exception>
    internal static Uri ParseAddress(string source)
    {
        if (!Uri.TryCreate(source, UriKind.Absolute, out var address))
        {
            throw new VelaRegistryRestoreException($"Registry URL '{source}' is not a valid absolute URI.");
        }

        if (HasCredentials(source))
        {
            throw new VelaRegistryRestoreException(CredentialsMessage);
        }

        if (address.Scheme is not ("file" or "http" or "https"))
        {
            throw new VelaRegistryRestoreException($"Registry scheme '{address.Scheme}' is not supported.");
        }

        // "%00" in a file URL is a null character, which no path can have.
        return address.IsFile && address.LocalPath.Contains('\0')
            ? throw new VelaRegistryRestoreException($"Registry URL '{source}' has a null character.")
            : address;
    }

    private static JsonObject? ReadSettings()
    {
        var file = new FileInfo(SettingsPath);
        if (!file.Exists)
        {
            return null;
        }

        try
        {
            return file.Length <= MaxSettingsBytes && JsonNode.Parse(File.ReadAllText(file.FullName)) is JsonObject settings
                ? settings
                : throw new VelaRegistryRestoreException($"Settings file '{file.FullName}' must contain a JSON object.");
        }
        catch (JsonException exception)
        {
            throw new VelaRegistryRestoreException($"Settings file '{file.FullName}' is not valid JSON: {exception.Message}", exception);
        }
    }
}
