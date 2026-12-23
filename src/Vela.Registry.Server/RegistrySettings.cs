using System.Net;

namespace Vela.Registry.Server;

/// <summary>Validated configuration; see <c>docs/registry-security.md</c> for the environment variables.</summary>
internal sealed class RegistrySettings
{
    public const long DefaultMaxPackageBytes = 32L * 1024 * 1024;
    public const long DefaultMaxExpandedBytes = 256L * 1024 * 1024;
    public const int DefaultMaxArchiveEntries = 10_000;
    public const string DatabaseFile = "registry.db";
    private const string PackagesDirectory = "packages";
    private const string RootsDirectory = "tuf";
    private const string ProtectionDirectory = "protection";

    /// <summary>The directories below the data path that a backup copies beside the database.</summary>
    public static readonly IReadOnlyList<string> BackupDirectories = [PackagesDirectory, RootsDirectory, ProtectionDirectory];

    private RegistrySettings()
    {
    }

    public required string Name { get; init; }

    /// <summary>Gets the public origin and base path, without a trailing slash. It never comes from the Host header.</summary>
    public required string PublicUrl { get; init; }

    public required string DataPath { get; init; }

    public required string KeysPath { get; init; }

    public required bool RegistrationOpen { get; init; }

    /// <summary>Gets the origins that may send cookie-authenticated writes; the first is PublicUrl's.</summary>
    public required IReadOnlySet<string> AllowedOrigins { get; init; }

    public required IReadOnlyList<IPNetwork> TrustedProxies { get; init; }

    /// <summary>Gets whether credentials require HTTPS: always, except when PublicUrl is a plain HTTP development address.</summary>
    public required bool RequireHttps { get; init; }

    public required long MaxPackageBytes { get; init; }

    public required long MaxExpandedBytes { get; init; }

    public required int MaxArchiveEntries { get; init; }

    public required int MaxConcurrentUploads { get; init; }

    /// <summary>Gets how many uploads one account, and one client network, may have in progress.</summary>
    public required int MaxUploadsPerClient { get; init; }

    /// <summary>Gets the average rate below which a request body is given up, after a few seconds of grace.</summary>
    public required int MinUploadBytesPerSecond { get; init; }

    /// <summary>Gets how long one upload may take in total. The proxy in front should allow a little more.</summary>
    public required TimeSpan UploadTimeout { get; init; }

    /// <summary>Gets how many versions one account may publish in a day (UTC), unless it has its own limit.</summary>
    public required long MaxVersionsPerDay { get; init; }

    /// <summary>Gets how many packages one account may create in a day.</summary>
    public required long MaxNewPackagesPerDay { get; init; }

    /// <summary>Gets how much one account may publish in a day.</summary>
    public required long MaxBytesPerDay { get; init; }

    /// <summary>Gets how much one account may keep.</summary>
    public required long MaxAccountBytes { get; init; }

    /// <summary>Gets how much every account together may keep.</summary>
    public required long MaxTotalBytes { get; init; }

    /// <summary>Gets the length at which the signed list accepts no more versions; clients refuse one above 32 MiB.</summary>
    public required long MaxSignedListBytes { get; init; }

    public required int ReadRequestsPerMinute { get; init; }

    public required int WriteRequestsPerMinute { get; init; }

    public required int AuthRequestsPerMinute { get; init; }

    public required TimeSpan TargetsLifetime { get; init; }

    public string SourceUrl => PublicUrl + "/v3/index.json";

    public string PackagesPath => Path.Combine(DataPath, PackagesDirectory);

    public string UploadsPath => Path.Combine(DataPath, "uploads");

    public string RootsPath => Path.Combine(DataPath, RootsDirectory);

    public string ProtectionPath => Path.Combine(DataPath, ProtectionDirectory);

    public string DatabasePath => Path.Combine(DataPath, DatabaseFile);

    public static string ReadDataPath(IConfiguration configuration) => Path.GetFullPath(Required(configuration, "DataPath"));

    public static RegistrySettings FromConfiguration(IConfiguration configuration)
    {
        var publicUrl = ReadOrigin(Required(configuration, "PublicUrl"), "PublicUrl", allowPath: true);
        var insecure = publicUrl.Scheme == Uri.UriSchemeHttp;
        if (insecure && !publicUrl.IsLoopback && !configuration.GetValue("Registry:AllowInsecureHttp", false))
        {
            throw Invalid("PublicUrl must use https. Plain http is accepted for loopback, or with Registry:AllowInsecureHttp=true on an isolated network.");
        }

        var origins = new HashSet<string>(StringComparer.Ordinal) { publicUrl.GetLeftPart(UriPartial.Authority) };
        foreach (var origin in Items(configuration, "AllowedOrigins"))
        {
            origins.Add(ReadOrigin(origin, "AllowedOrigins", allowPath: false).GetLeftPart(UriPartial.Authority));
        }

        return new RegistrySettings
        {
            Name = configuration["Registry:Name"] is { Length: > 0 } name ? name : "Vela Packages",
            PublicUrl = publicUrl.GetLeftPart(UriPartial.Path).TrimEnd('/'),
            DataPath = ReadDataPath(configuration),
            KeysPath = Path.GetFullPath(Required(configuration, "KeysPath")),
            RegistrationOpen = configuration["Registry:Registration"] switch
            {
                null or "" or "closed" => false,
                "open" => true,
                _ => throw Invalid("Registration must be 'open' or 'closed'.")
            },
            AllowedOrigins = origins,
            TrustedProxies = Items(configuration, "TrustedProxies").Select(ParseNetwork).ToArray(),
            RequireHttps = !insecure,
            MaxPackageBytes = Number(configuration, "MaxPackageBytes", DefaultMaxPackageBytes, 256L * 1024 * 1024),
            MaxExpandedBytes = Number(configuration, "MaxExpandedBytes", DefaultMaxExpandedBytes, DefaultMaxExpandedBytes),
            MaxArchiveEntries = (int)Number(configuration, "MaxArchiveEntries", DefaultMaxArchiveEntries, DefaultMaxArchiveEntries),
            MaxConcurrentUploads = (int)Number(configuration, "MaxConcurrentUploads", 4, 64),
            MaxUploadsPerClient = (int)Number(configuration, "MaxUploadsPerClient", 2, 64),
            MinUploadBytesPerSecond = (int)Number(configuration, "MinUploadBytesPerSecond", 8 * 1024, 1024 * 1024),
            UploadTimeout = TimeSpan.FromSeconds(Number(configuration, "UploadTimeoutSeconds", 600, 3600)),
            MaxVersionsPerDay = Number(configuration, "MaxVersionsPerDay", 200, long.MaxValue),
            MaxNewPackagesPerDay = Number(configuration, "MaxNewPackagesPerDay", 50, long.MaxValue),
            MaxBytesPerDay = Number(configuration, "MaxBytesPerDay", 256L * 1024 * 1024, long.MaxValue / 2),
            MaxAccountBytes = Number(configuration, "MaxAccountBytes", 1024L * 1024 * 1024, long.MaxValue / 2),
            MaxTotalBytes = Number(configuration, "MaxTotalBytes", 20L * 1024 * 1024 * 1024, long.MaxValue / 2),
            // Unlisting makes an entry a little longer and is never refused, so the maximum stays below what clients read.
            MaxSignedListBytes = Number(configuration, "MaxSignedListBytes", 16L * 1024 * 1024, 30L * 1024 * 1024),
            ReadRequestsPerMinute = (int)Number(configuration, "ReadRequestsPerMinute", 1200, 1_000_000),
            WriteRequestsPerMinute = (int)Number(configuration, "WriteRequestsPerMinute", 60, 1_000_000),
            AuthRequestsPerMinute = (int)Number(configuration, "AuthRequestsPerMinute", 10, 1_000_000),
            TargetsLifetime = TimeSpan.FromDays(Number(configuration, "TargetsLifetimeDays", 14, 365))
        };
    }

    private static string Required(IConfiguration configuration, string key) =>
        configuration["Registry:" + key] is { Length: > 0 } value
            ? value
            : throw Invalid($"{key} is required (environment variable Registry__{key}).");

    private static string[] Items(IConfiguration configuration, string key) =>
        (configuration["Registry:" + key] ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static long Number(IConfiguration configuration, string key, long fallback, long maximum)
    {
        var value = configuration.GetValue("Registry:" + key, fallback);
        return value >= 1 && value <= maximum ? value : throw Invalid($"{key} must be between 1 and {maximum}.");
    }

    private static Uri ReadOrigin(string text, string key, bool allowPath) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
        && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0
        && (allowPath || uri.AbsolutePath == "/")
            ? uri
            : throw Invalid($"{key} must be an absolute http or https URL without credentials, query or fragment.");

    private static IPNetwork ParseNetwork(string text)
    {
        if (IPNetwork.TryParse(text, out var network))
        {
            return network;
        }

        return IPAddress.TryParse(text, out var address)
            ? new IPNetwork(address, address.GetAddressBytes().Length * 8)
            : throw Invalid($"TrustedProxies: '{text}' is not an IP address or a CIDR range.");
    }

    private static InvalidOperationException Invalid(string message) => new("Registry configuration: " + message);
}
