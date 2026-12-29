using System.Globalization;
using Vela.Packages;

namespace Vela.Registry.Server;

/// <summary>The administration commands of the executable. Without a command it serves.</summary>
internal static class RegistryCommands
{
    private const string Usage =
        $"""
        vela-registry [serve]                              start the server (default)
        vela-registry init-trust --out DIR                 create the offline root key, the online targets key and 1.root.json
        vela-registry renew-trust --dir DIR [--new-targets-key] [--new-root-key]
                                                           sign the next root with the offline key before the current one expires
        vela-registry create-admin HANDLE EMAIL            create an administrator; the password is read from stdin
        vela-registry reset-password HANDLE [--disable-two-factor]
                                                           set a password read from stdin, end the account's sessions and
                                                           delete its API keys
        vela-registry import DIR [--owner HANDLE]          publish every .vpkg and .vlpkg file below DIR
        vela-registry export-static --packages DIR --out DIR --public-url URL [--keys DIR] [--expires-days 90]
                                                           write a read-only registry as static files from a directory of .vpkg files
        {ModerationCommands.Usage}
        vela-registry backup DIR                           copy a consistent snapshot of the registry; keys are not included
        vela-registry healthcheck                          exit with 0 when the local server is healthy

        Configuration: Registry__PublicUrl, Registry__DataPath and Registry__KeysPath are required to serve.
        """;

    public static async Task<int> RunAsync(string[] args, TextReader input, TextWriter output, TextWriter error)
    {
        try
        {
            var command = args.Length == 0 || args[0].StartsWith("--", StringComparison.Ordinal) ? "serve" : args[0];
            string[] rest = args.Length == 0 || command != args[0] ? args : args[1..];
            switch (command)
            {
                case "serve":
                    var app = RegistryApplication.Build(rest);
                    await app.RunAsync().ConfigureAwait(false);
                    return 0;
                case "init-trust":
                    RegistryTrustCommands.Initialize(Option(rest, "--out"), TimeProvider.System, output);
                    return 0;
                case "renew-trust":
                    RegistryTrustCommands.Renew(
                        Option(rest, "--dir"), rest.Contains("--new-root-key", StringComparer.Ordinal), rest.Contains("--new-targets-key", StringComparer.Ordinal),
                        TimeProvider.System, output);
                    return 0;
                case "create-admin" when rest.Length == 2:
                    return await WithServicesAsync(async services =>
                    {
                        await services.GetRequiredService<AccountService>()
                            .CreateAsync(rest[0], rest[1], await ReadPasswordAsync(input, output).ConfigureAwait(false), isAdmin: true, CancellationToken.None).ConfigureAwait(false);
                        await output.WriteLineAsync($"Administrator '{rest[0].ToLowerInvariant()}' created.").ConfigureAwait(false);
                    }).ConfigureAwait(false);
                case "reset-password" when rest.Length is 1 or 2 && (rest.Length == 1 || rest[1] == "--disable-two-factor"):
                    return await WithServicesAsync(async services =>
                    {
                        await services.GetRequiredService<AccountService>()
                            .ResetPasswordAsync(rest[0], await ReadPasswordAsync(input, output).ConfigureAwait(false), rest.Length == 2, CancellationToken.None).ConfigureAwait(false);
                        await output.WriteLineAsync($"Password of '{rest[0].ToLowerInvariant()}' changed; every session was closed and every API key was deleted.").ConfigureAwait(false);
                    }).ConfigureAwait(false);
                case "import" when rest.Length is 1 or 3:
                    return await WithServicesAsync(services => ImportAsync(services, rest[0], rest.Length == 3 ? Option(rest, "--owner") : null, output)).ConfigureAwait(false);
                case "set-limits" or "remove-version" or "remove-package" or "disable-account" or "audit":
                    var understood = false;
                    await WithServicesAsync(async services => understood = await ModerationCommands.RunAsync(services, command, rest, output).ConfigureAwait(false)).ConfigureAwait(false);
                    if (!understood)
                    {
                        goto default;
                    }

                    return 0;
                case "backup" when rest.Length == 1:
                    return await BackupAsync(RegistrySettings.ReadDataPath(ReadEnvironment()), rest[0], output).ConfigureAwait(false);
                case "export-static":
                    StaticFeedExporter.Export(
                        Option(rest, "--packages"), Option(rest, "--out"), Option(rest, "--public-url"),
                        rest.Contains("--keys", StringComparer.Ordinal) ? Option(rest, "--keys") : null,
                        TimeSpan.FromDays(rest.Contains("--expires-days", StringComparer.Ordinal) ? Days(Option(rest, "--expires-days")) : 90),
                        TimeProvider.System, output);
                    return 0;
                case "healthcheck":
                    return await CheckHealthAsync().ConfigureAwait(false);
                case "help" or "-h":
                    await output.WriteLineAsync(Usage).ConfigureAwait(false);
                    return 0;
                default:
                    await error.WriteLineAsync(Usage).ConfigureAwait(false);
                    return 2;
            }
        }
        catch (Exception exception) when (exception is RegistryProblem or InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            await error.WriteLineAsync("vela-registry: " + exception.Message).ConfigureAwait(false);
            return 1;
        }
    }

    internal static async Task<int> ImportAsync(IServiceProvider services, string directory, string? ownerHandle, TextWriter output)
    {
        const int BatchSize = 200;
        var publisher = services.GetRequiredService<PackagePublisher>();
        var quota = services.GetRequiredService<PublishQuota>();
        var owner = services.GetRequiredService<RegistryDatabase>().Read(session => session.First(
            ownerHandle is null
                ? "SELECT id, handle FROM users WHERE is_admin AND $handle IS NULL ORDER BY id LIMIT 1"
                : "SELECT id, handle FROM users WHERE handle = $handle",
            static row => new Caller(row.GetInt64(0), row.GetString(1), IsAdmin: true, Key: null), ("$handle", ownerHandle?.ToLowerInvariant())))
            ?? throw new InvalidOperationException(ownerHandle is null ? "Create an administrator first, or name an account with --owner." : $"There is no account '{ownerHandle}'.");

        var files = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Where(static path => Path.GetExtension(path) is ".vpkg" or VelaDependencyArchive.Extension)
            .Order(StringComparer.Ordinal);
        var (imported, total) = (0, 0);
        foreach (var chunk in files.Chunk(BatchSize))
        {
            var staged = new List<StagedPackage>(chunk.Length);
            try
            {
                foreach (var path in chunk)
                {
                    total++;
                    await using var content = File.OpenRead(path);
                    try
                    {
                        staged.Add(await publisher.StageAsync(content, Path.GetExtension(path) != ".vpkg", CancellationToken.None, import: true).ConfigureAwait(false));
                    }
                    catch (RegistryProblem problem)
                    {
                        await output.WriteLineAsync($"skipped {path}: {problem.Message}").ConfigureAwait(false);
                    }
                }

                var (added, skipped) = await publisher.ImportAsync(owner, staged).ConfigureAwait(false);
                imported += added;
                foreach (var reason in skipped)
                {
                    await output.WriteLineAsync("skipped: " + reason).ConfigureAwait(false);
                }
            }
            finally
            {
                foreach (var package in staged)
                {
                    package.Dispose();
                }
            }
        }

        await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"{imported} of {total} archives imported for '{owner.Handle}'; existing versions were left as they are."))
            .ConfigureAwait(false);
        var (limits, used) = services.GetRequiredService<RegistryDatabase>().Read(session => (quota.Limits(session, owner.UserId), quota.Usage(session, owner.UserId)));
        if (used.TotalBytes > limits.TotalBytes)
        {
            await output.WriteLineAsync(
                $"'{owner.Handle}' now keeps {PublishQuota.Size(used.TotalBytes)}, more than its limit of {PublishQuota.Size(limits.TotalBytes)}, and cannot push until you raise it with set-limits.")
                .ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>Copies the database first: every file it names exists already, because files are written before rows.</summary>
    internal static async Task<int> BackupAsync(string dataPath, string directory, TextWriter output)
    {
        var database = Path.Combine(dataPath, RegistrySettings.DatabaseFile);
        if (!File.Exists(database))
        {
            throw new InvalidOperationException($"There is no registry in '{dataPath}'. Check Registry__DataPath.");
        }

        directory = Path.GetFullPath(directory);
        Directory.CreateDirectory(directory);
        var staged = Path.Combine(directory, "registry.db.tmp");
        File.Delete(staged);
        RegistryDatabase.Copy(database, staged);
        var copied = 0;
        foreach (var source in RegistrySettings.BackupDirectories.Select(name => Path.Combine(dataPath, name)).Where(Directory.Exists))
        {
            foreach (var path in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(directory, Path.GetRelativePath(dataPath, path));
                if (new FileInfo(target) is { Exists: true } existing && existing.Length == new FileInfo(path).Length)
                {
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(path, target + ".tmp", overwrite: true);
                File.Move(target + ".tmp", target, overwrite: true);
                copied++;
            }
        }

        File.Move(staged, Path.Combine(directory, "registry.db"), overwrite: true);
        await output.WriteLineAsync($"Backup complete: the database and {copied} new files in '{directory}'. Keep the keys directory separately.").ConfigureAwait(false);
        return 0;
    }

    private static async Task<int> WithServicesAsync(Func<IServiceProvider, Task> action)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        RegistryApplication.AddServices(services, RegistrySettings.FromConfiguration(ReadEnvironment()));
        await using var provider = services.BuildServiceProvider();
        await action(provider).ConfigureAwait(false);
        return 0;
    }

    private static IConfigurationRoot ReadEnvironment() => new ConfigurationBuilder().AddEnvironmentVariables().Build();

    private static async Task<int> CheckHealthAsync()
    {
        var port = Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS")?.Split(';')[0] is { Length: > 0 } configured ? configured : "8080";
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
        try
        {
            using var response = await client.GetAsync(new Uri($"http://127.0.0.1:{port}/health")).ConfigureAwait(false);
            return response.IsSuccessStatusCode ? 0 : 1;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return 1;
        }
    }

    private static async Task<string> ReadPasswordAsync(TextReader input, TextWriter output)
    {
        if (!Console.IsInputRedirected && ReferenceEquals(input, Console.In))
        {
            await output.WriteLineAsync("Password (shown while you type):").ConfigureAwait(false);
        }

        return (await input.ReadLineAsync().ConfigureAwait(false))?.TrimEnd('\r')
            ?? throw new InvalidOperationException("The password is read from standard input, and it was empty.");
    }

    private static int Days(string text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var days) && days is > 0 and <= 365
        ? days
        : throw new ArgumentException("--expires-days must be between 1 and 365.");

    private static string Option(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length && !args[index + 1].StartsWith("--", StringComparison.Ordinal)
            ? args[index + 1]
            : throw new ArgumentException($"{name} needs a value.");
    }
}
