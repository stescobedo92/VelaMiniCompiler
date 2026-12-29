using Spectre.Console;
using Vela.Backend;
using Vela.Packages;

internal static partial class VelaCommandLine
{
    private const string PackageSubcommands = "pack, source, trust, login, logout, push, search, add, restore, remove, update, or outdated";

    private static async Task<int> PackageAsync(CommandOptions options, VelaConsoleRenderer renderer, CancellationToken cancellationToken)
    {
        return options.SubCommand switch
        {
            "pack" => PackagePack(options, renderer),
            "source" => PackageSource(options, renderer),
            "trust" => await PackageTrustAsync(options, renderer, cancellationToken),
            "login" => PackageLogin(options, renderer),
            "logout" => PackageLogout(options, renderer),
            "push" => await PackagePushAsync(options, renderer, cancellationToken),
            "restore" => await PackageRestoreAsync(options, renderer, cancellationToken),
            "search" => await PackageSearchAsync(options, renderer, cancellationToken),
            "add" => await PackageAddAsync(options, renderer, cancellationToken),
            "remove" => PackageRemove(options, renderer),
            "update" => await PackageUpdateAsync(options, renderer, cancellationToken),
            "outdated" => await PackageOutdatedAsync(options, renderer, cancellationToken),
            null => Fail(renderer, $"The package command requires a subcommand: {PackageSubcommands}."),
            _ => Fail(renderer, $"Unknown package subcommand '{options.SubCommand}'. Use {PackageSubcommands}.")
        };
    }

    private static int PackagePack(CommandOptions options, VelaConsoleRenderer renderer)
    {
        var packagePath = options.InputPath ?? Directory.GetCurrentDirectory();
        if (options.OutputDirectory is not null)
        {
            OutputFiles.RequireNoLinks(options.OutputDirectory);
        }

        renderer.Status("Packing", Path.GetFullPath(packagePath));
        var archivePath = VelaPackageArchive.Pack(packagePath, options.VersionOverride, options.OutputDirectory);
        var manifest = VelaPackageArchive.ReadManifest(archivePath);
        foreach (var dependency in VelaPackageResolver.LoadManifest(packagePath).Dependencies.Where(static dependency => dependency.VersionRange is null))
        {
            renderer.Detail("Warning", $"'{dependency.Name}' is a local path. A registry refuses the package until it depends on a published version.");
        }

        renderer.Success("Finished", $"{manifest.Name} v{manifest.Version} ({manifest.Kind})");
        renderer.Detail("Archive", archivePath);
        renderer.Detail("Files", $"{manifest.Files.Count} file(s), {DescribeArtifactSize(archivePath)}");
        return 0;
    }

    private static int PackageSource(CommandOptions options, VelaConsoleRenderer renderer)
    {
        if (options.InputPath is null)
        {
            renderer.Success("Default", VelaRegistrySource.FindDefault() ?? "no registry; set one with 'vela package source https://HOST/v3/index.json'");
            return 0;
        }

        var source = options.InputPath == "none" ? null : VelaRegistrySource.Normalize(options.InputPath);
        VelaRegistrySource.SaveDefault(source);
        renderer.Success("Finished", source is null ? "the default registry was removed" : $"{source} is now your default registry");
        renderer.Detail("Location", VelaRegistrySource.SettingsPath);
        if (Environment.GetEnvironmentVariable(VelaRegistrySource.Variable) is { Length: > 0 } current)
        {
            renderer.Detail("Warning", $"{VelaRegistrySource.Variable} is set to {VelaRegistrySource.Describe(current)} and takes precedence");
        }

        return 0;
    }

    private static async Task<int> PackageTrustAsync(CommandOptions options, VelaConsoleRenderer renderer, CancellationToken cancellationToken)
    {
        var source = ResolveSource(options.Source);
        renderer.Status("Reading", $"the signed root of {source}");
        using var client = CreateRestoreClient(options, renderer);
        var trust = await client.TrustAsync(source, options.Fingerprint, cancellationToken);
        renderer.Detail("Fingerprint", trust.Fingerprint);
        if (options.Fingerprint is null)
        {
            return trust.PreviousFingerprint is not null
                ? Finish($"{trust.Source} was already trusted")
                : Fail(renderer, "Nothing was trusted. Compare the fingerprint above with the one that the registry's operator publishes, and if they match run: "
                    + $"vela package trust --source {source} --fingerprint {trust.Fingerprint}");
        }

        return Finish(trust.PreviousFingerprint is null ? $"{trust.Source} is trusted" : $"{trust.Source} was already trusted");

        int Finish(string message)
        {
            renderer.Success("Finished", message);
            renderer.Detail("Location", trust.RecordPath);
            return 0;
        }
    }

    private static int PackageLogin(CommandOptions options, VelaConsoleRenderer renderer)
    {
        var source = ResolveSource(options.Source);
        var apiKey = options.ApiKey ?? ReadApiKeyVariable();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            if (Console.IsInputRedirected)
            {
                apiKey = Console.In.ReadLine();
            }
            else
            {
                apiKey = AnsiConsole.Prompt(new TextPrompt<string>("API key from your publisher profile:").Secret());
            }
        }

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return Fail(renderer, "An API key is required. Enter it when prompted, pass it through standard input, or set VELA_API_KEY.");
        }

        var store = new VelaRegistryCredentialStore();
        store.Save(source, apiKey.Trim());
        renderer.Success("Finished", $"credential stored for {VelaRegistryCredentialStore.NormalizeSource(source)}");
        renderer.Detail("Location", store.Location);
        return 0;
    }

    private static int PackageLogout(CommandOptions options, VelaConsoleRenderer renderer)
    {
        var source = ResolveSource(options.Source);
        var store = new VelaRegistryCredentialStore();
        if (!store.Remove(source))
        {
            return Fail(renderer, $"No stored credential for {VelaRegistryCredentialStore.NormalizeSource(source)}.");
        }

        renderer.Success("Finished", $"credential removed for {VelaRegistryCredentialStore.NormalizeSource(source)}");
        return 0;
    }

    private static async Task<int> PackagePushAsync(CommandOptions options, VelaConsoleRenderer renderer, CancellationToken cancellationToken)
    {
        if (options.InputPath is null)
        {
            return Fail(renderer, "The push subcommand requires a .vpkg archive: vela package push ./artifacts/MyLib.1.0.0.vpkg");
        }

        var archivePath = Path.GetFullPath(options.InputPath);
        if (!string.Equals(Path.GetExtension(archivePath), VelaPackageArchive.Extension, StringComparison.OrdinalIgnoreCase))
        {
            return Fail(renderer, $"The push subcommand accepts a {VelaPackageArchive.Extension} archive created by 'vela package pack'.");
        }

        var manifest = VelaPackageArchive.ReadManifest(archivePath);
        var source = ResolveSource(options.Source);

        // A read-only registry is reported before asking for a key that it could never accept.
        renderer.Status("Resolving", $"publish endpoint from {VelaRegistryCredentialStore.NormalizeSource(source)}");
        using var client = new VelaRegistryClient();
        var endpoint = await client.ResolvePublishEndpointAsync(source, cancellationToken);
        var apiKey = options.ApiKey
            ?? ReadApiKeyVariable()
            ?? new VelaRegistryCredentialStore().Find(source);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return Fail(renderer, $"No API key for {VelaRegistryCredentialStore.NormalizeSource(source)}. Run 'vela package login' first or set VELA_API_KEY.");
        }

        renderer.Status("Publishing", $"{manifest.Name} v{manifest.Version} to {endpoint}");
        var result = await client.PushAsync(archivePath, endpoint, apiKey.Trim(), cancellationToken);
        renderer.Success("Finished", result.Message);
        renderer.Detail("Archive", $"{Path.GetFileName(archivePath)} ({DescribeArtifactSize(archivePath)})");
        return 0;
    }

    private static async Task<int> PackageSearchAsync(CommandOptions options, VelaConsoleRenderer renderer, CancellationToken cancellationToken)
    {
        var query = options.InputPath ?? string.Empty;
        var source = ResolveSource(options.Source, allowLocalDirectory: true);
        renderer.Status("Searching", $"{(query.Length == 0 ? "all packages" : $"'{query}'")} in {source}");
        using var client = new VelaRegistrySearchClient();
        var page = await client.SearchAsync(source, query, cancellationToken: cancellationToken);
        foreach (var result in page.Results)
        {
            renderer.Detail(result.Name, $"v{result.Version} ({result.Kind}) — versions: {string.Join(", ", result.Versions)}");
        }

        renderer.Success("Finished", $"{page.Total} package(s) matched");
        return 0;
    }

    private static async Task<int> PackageRestoreAsync(CommandOptions options, VelaConsoleRenderer renderer, CancellationToken cancellationToken)
    {
        using var client = CreateRestoreClient(options, renderer);
        if (options.InputPath is null || (options.VersionOverride is null && IsProject(options.InputPath)))
        {
            var project = Path.GetFullPath(options.InputPath ?? Directory.GetCurrentDirectory());
            if (!IsProject(project))
            {
                return Fail(renderer, $"'{project}' has no vela.toml. Usage: vela package restore [package-directory] | <name> [--version range] [--source url]");
            }

            if (options.Source is not null || options.VersionOverride is not null)
            {
                return Fail(renderer, "Options --source and --version restore one named package; a project declares its own registries and versions.");
            }

            renderer.Status("Restoring", project);
            var graph = await VelaPackageRestorer.RestoreAsync(project, client, lockedOnly: options.Locked, offline: options.Offline, cancellationToken: cancellationToken);
            PrintRegistryPackages(graph, renderer);
            return 0;
        }

        if (options.Locked || options.Offline)
        {
            return Fail(renderer, $"Option {(options.Locked ? "--locked restores a project as its vela.lock says" : "--offline restores a project from the package cache")}; it does not apply to one named package.");
        }

        var version = options.VersionOverride ?? "*";
        var source = ResolveSource(options.Source, allowLocalDirectory: true);
        renderer.Status("Restoring", $"{options.InputPath}@{version} from {source}");
        var restored = await client.RestoreAsync(options.InputPath, version, source, cancellationToken);
        renderer.Success("Finished", $"{restored.Name} v{restored.Version}");
        renderer.Detail("Path", restored.Path);
        return 0;
    }

    private static async Task<int> PackageAddAsync(CommandOptions options, VelaConsoleRenderer renderer, CancellationToken cancellationToken)
    {
        const string Usage = "Usage: vela package add <name>[@<range>] [package-directory] [--source url]";
        if (options.InputPath is null)
        {
            return Fail(renderer, Usage);
        }

        var name = options.InputPath;
        string? range = options.VersionOverride;
        var at = name.LastIndexOf('@');
        if (at > 0)
        {
            range ??= name[(at + 1)..];
            name = name[..at];
        }

        if (range?.Length == 0 || name.Length == 0)
        {
            return Fail(renderer, Usage);
        }

        var project = options.SecondaryInputPath ?? Directory.GetCurrentDirectory();
        _ = VelaPackageResolver.LoadManifest(project);
        var source = ResolveSource(options.Source, allowLocalDirectory: true);
        renderer.Status("Restoring", $"{name}@{range ?? "latest"} from {source}");
        using var client = CreateRestoreClient(options, renderer);

        // The registry decides the spelling of the name, and a package that does not exist never reaches the manifest.
        var restored = await client.RestoreAsync(name, range ?? "*", source, cancellationToken);

        // Any version would also accept a later one that breaks the program. This range accepts only the compatible ones.
        range ??= $"^{restored.Version}";
        var changed = false;
        var graph = await EditAndRestoreAsync(
            project,
            () => changed = VelaPackageManifestEditor.AddOrUpdateRegistryDependency(project, restored.Name, range, source),
            client,
            updated => string.Equals(updated, restored.Name, StringComparison.OrdinalIgnoreCase),
            cancellationToken);

        // Another package may need an older one than the newest that the range accepts.
        var added = graph.Packages.First(package => package.Name == restored.Name);
        PrintAdjusted(graph, renderer);
        renderer.Success("Finished", changed
            ? $"added {added.Name} v{added.Version} ({range})"
            : $"{added.Name} v{added.Version} already declared ({range})");
        renderer.Detail("Path", added.RootDirectory);
        return 0;
    }

    private static int PackageRemove(CommandOptions options, VelaConsoleRenderer renderer)
    {
        if (options.InputPath is null)
        {
            return Fail(renderer, "Usage: vela package remove <name> [package-directory]");
        }

        var project = options.SecondaryInputPath ?? Directory.GetCurrentDirectory();
        if (!VelaPackageManifestEditor.RemoveDependency(project, options.InputPath))
        {
            return Fail(renderer, $"Dependency '{options.InputPath}' is not declared in '{Path.GetFullPath(project)}'.");
        }

        _ = VelaPackageResolver.Resolve(project);
        renderer.Success("Finished", $"removed {options.InputPath}");
        return 0;
    }

    private static async Task<int> PackageUpdateAsync(CommandOptions options, VelaConsoleRenderer renderer, CancellationToken cancellationToken)
    {
        string? specificName = null;
        var project = Directory.GetCurrentDirectory();
        if (options.SecondaryInputPath is not null)
        {
            specificName = options.InputPath;
            project = options.SecondaryInputPath;
        }
        else if (options.InputPath is not null && options.VersionOverride is not null)
        {
            specificName = options.InputPath;
        }
        else if (options.InputPath is not null)
        {
            project = options.InputPath;
        }

        var manifest = VelaPackageResolver.LoadManifest(project);
        var dependencies = manifest.Dependencies
            .Where(dependency => dependency.VersionRange is not null
                && (specificName is null || string.Equals(dependency.Name, specificName, StringComparison.Ordinal)))
            .ToArray();
        if (dependencies.Length == 0)
        {
            return Fail(renderer, specificName is null
                ? $"No registry dependencies are declared in '{manifest.ManifestPath}'."
                : $"Registry dependency '{specificName}' is not declared in '{manifest.ManifestPath}'.");
        }

        var before = VelaPackageResolver.ReadLock(manifest.ManifestPath);
        renderer.Status("Updating", specificName ?? $"{dependencies.Length} registry dependenc{(dependencies.Length == 1 ? "y" : "ies")}");
        using var client = CreateRestoreClient(options, renderer);
        var graph = await EditAndRestoreAsync(
            project,
            () =>
            {
                foreach (var dependency in dependencies)
                {
                    // A dependency that follows the user's default registry keeps doing so.
                    var source = options.Source is not null ? VelaRegistrySource.Normalize(options.Source)
                        : dependency.Source ?? (VelaRegistrySource.FindDefault() is null ? FindLocalRegistry() : null);
                    VelaPackageManifestEditor.AddOrUpdateRegistryDependency(
                        project, dependency.Name, specificName is null ? dependency.VersionRange! : options.VersionOverride ?? dependency.VersionRange!, source);
                }
            },
            client,
            specificName is null ? static _ => true : name => string.Equals(name, specificName, StringComparison.OrdinalIgnoreCase),
            cancellationToken);
        foreach (var (name, entry) in VelaPackageResolver.ReadLock(manifest.ManifestPath))
        {
            if (entry.DescribeChange(before.GetValueOrDefault(name)) is { } change)
            {
                renderer.Detail(name, change);
            }
            else if (dependencies.Any(dependency => dependency.Name == name))
            {
                renderer.Detail(name, $"v{entry.Version} (latest allowed)");
            }
        }

        PrintAdjusted(graph, renderer);
        renderer.Success("Finished", $"updated {dependencies.Length} registry dependenc{(dependencies.Length == 1 ? "y" : "ies")}");
        return 0;
    }

    private static async Task<int> PackageOutdatedAsync(CommandOptions options, VelaConsoleRenderer renderer, CancellationToken cancellationToken)
    {
        var project = options.InputPath ?? Directory.GetCurrentDirectory();
        var manifest = VelaPackageResolver.LoadManifest(project);
        var dependencies = manifest.Dependencies.Where(static dependency => dependency.VersionRange is not null).ToArray();
        if (dependencies.Length == 0)
        {
            renderer.Success("Finished", "no registry dependencies declared");
            return 0;
        }

        var locked = VelaPackageResolver.ReadLockedVersions(project);
        using var search = new VelaRegistrySearchClient();
        var outdated = 0;
        foreach (var dependency in dependencies)
        {
            var source = ResolveSource(options.Source ?? dependency.Source, allowLocalDirectory: true);
            var page = await search.SearchAsync(source, dependency.Name, cancellationToken: cancellationToken);
            var result = page.Results.FirstOrDefault(candidate => string.Equals(candidate.Name, dependency.Name, StringComparison.OrdinalIgnoreCase));
            var versions = result?.Versions
                .Select(static text => SemVer.TryParse(text, out var parsed) ? parsed : null)
                .OfType<SemVer>()
                .OrderDescending()
                .ToArray() ?? [];
            var latestAllowed = versions.FirstOrDefault(version => SemVer.Satisfies(version, dependency.VersionRange!));
            var latest = versions.FirstOrDefault(static version => !version.IsPrerelease) ?? versions.FirstOrDefault();
            var installed = locked.TryGetValue(dependency.Name, out var version) ? $"v{version}" : "not restored";
            var status = latestAllowed is not null && !string.Equals(installed, $"v{latestAllowed}", StringComparison.Ordinal)
                ? "update available"
                : latest is not null && latestAllowed is not null && latest > latestAllowed
                    ? "newer outside range"
                    : "up to date";
            if (status != "up to date")
            {
                outdated++;
            }

            renderer.Detail(
                dependency.Name,
                $"{dependency.VersionRange}: installed {installed}, latest allowed {(latestAllowed is null ? "none" : $"v{latestAllowed}")}, latest {(latest is null ? "none" : $"v{latest}")} — {status}");
        }

        renderer.Success("Finished", outdated == 0 ? "all registry dependencies are up to date" : $"{outdated} registry dependenc{(outdated == 1 ? "y has" : "ies have")} updates available");
        return 0;
    }

    /// <summary>Reads <c>VELA_API_KEY</c>. Shells and CI systems set a missing secret to an empty text, which means no key.</summary>
    private static string? ReadApiKeyVariable() =>
        Environment.GetEnvironmentVariable("VELA_API_KEY") is { } key && !string.IsNullOrWhiteSpace(key) ? key : null;

    /// <summary>Edits a manifest and restores the project, or leaves the manifest and the lock file as they were.</summary>
    private static async Task<VelaPackageGraph> EditAndRestoreAsync(
        string project, Action edit, VelaRestoreClient client, Func<string, bool> update, CancellationToken cancellationToken)
    {
        var manifestPath = VelaPackageResolver.LoadManifest(project).ManifestPath;
        var manifest = await File.ReadAllBytesAsync(manifestPath, cancellationToken);
        try
        {
            edit();
            return await VelaPackageRestorer.RestoreAsync(project, client, update, cancellationToken: cancellationToken);
        }
        catch
        {
            // The lock file is written last, so only the manifest can have changed.
            await File.WriteAllBytesAsync(manifestPath, manifest, CancellationToken.None);
            throw;
        }
    }

    private static VelaRestoreClient CreateRestoreClient(CommandOptions options, VelaConsoleRenderer renderer)
    {
        var environment = VelaRestoreOptions.FromEnvironment();
        if (options.AllowUnsigned && !environment.AllowUnsigned)
        {
            renderer.Detail("Warning", $"packages of unsigned registries are not verified; building with them also needs {VelaRestoreOptions.AllowUnsignedVariable}=1");
        }

        return new VelaRestoreClient(new VelaPackageCache(), environment with
        {
            TrustedRootPath = options.TrustedRootPath ?? environment.TrustedRootPath,
            AllowUnsigned = options.AllowUnsigned || environment.AllowUnsigned,
            ReuseVerifiedMetadata = true,
            OnTrustAnchored = (source, fingerprint) => renderer.Detail("Trusted", $"{source} with root {fingerprint}")
        });
    }

    /// <summary>Chooses the registry of a command: <c>--source</c>, then the default of the environment or the user.</summary>
    private static string ResolveSource(string? source, bool allowLocalDirectory = false) =>
        source is not null
            ? VelaRegistrySource.Normalize(source)
            : VelaRegistrySource.FindDefault() ?? (allowLocalDirectory ? FindLocalRegistry() : null)
                ?? throw new VelaPackageException(
                    "No registry was given. Pass --source https://HOST/v3/index.json, or set your default with "
                    + $"'vela package source https://HOST/v3/index.json' or {VelaRegistrySource.Variable}.");

    private static string? FindLocalRegistry() =>
        Directory.Exists("registry") ? VelaRegistrySource.Normalize("registry") : null;

    private static bool IsProject(string path) =>
        File.Exists(Path.Combine(path, "vela.toml")) || (File.Exists(path) && Path.GetFileName(path) == "vela.toml");

    private static void PrintAdjusted(VelaPackageGraph graph, VelaConsoleRenderer renderer)
    {
        foreach (var package in graph.Adjusted)
        {
            renderer.Detail("Note", $"{package.Name} is at v{package.Version}, because '{package.RequestedBy}' needs {package.VersionRange}");
        }
    }

    private static void PrintRegistryPackages(VelaPackageGraph graph, VelaConsoleRenderer renderer)
    {
        var versions = VelaPackageResolver.ReadLockedVersions(graph.Root.RootDirectory);
        foreach (var (name, version) in versions)
        {
            renderer.Detail(name, $"v{version}");
        }

        PrintAdjusted(graph, renderer);
        renderer.Success("Finished", versions.Count == 0 ? "the project has no registry dependencies" : $"{versions.Count} registry package(s) ready");
        renderer.Detail("Lock file", graph.LockFilePath);
    }
}
