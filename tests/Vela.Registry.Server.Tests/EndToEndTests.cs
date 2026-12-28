using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Vela.Registry.Server.Tests;

/// <summary>What a person does: publish with one computer, then find, trust, add, restore, build and run with another.</summary>
public sealed class EndToEndTests
{
    private const string App = "include acme.greeting as greeting;\n\nfn main() -> Int {\n    print(greeting.total(40));\n    return 0;\n}\n";

    [Fact]
    public async Task APublishedPackageIsFoundTrustedAddedRestoredAndRun()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        var source = registry.Address + "v3/index.json";
        using var ana = await registry.SignUpAsync("ana");
        var key = await ana.CreateKeyAsync("acme.*");

        using var author = VelaCommand.Create();
        author.Environment["VELA_REGISTRY_SOURCE"] = source;

        // The key goes through standard input: other users of a computer can read the arguments of a command.
        Assert.Contains("API key is required", await author.FailAsync("package", "login"), StringComparison.Ordinal);
        author.Input = key + "\n";
        await author.SucceedAsync("package", "login");
        author.Input = string.Empty;
        author.Environment["VELA_API_KEY"] = string.Empty;
        await PublishAsync(author, "acme.numbers", "1.0.0", "fn numbers_two() -> Int { return 2; }");
        await PublishAsync(author, "Acme.Greeting", "1.0.0", GreetingSource(0), "acme.numbers = \"^1.0.0\"");
        var again = await author.FailAsync("package", "push", Archive(author, "Acme.Greeting", "acme.greeting", "1.0.0"));
        Assert.Contains("already published, and versions are immutable. Increase the version", again, StringComparison.Ordinal);

        using var user = VelaCommand.Create();
        Assert.Contains("--source", await user.FailAsync("package", "search", "greeting"), StringComparison.Ordinal);
        await user.SucceedAsync("package", "source", source);
        Assert.Contains("acme.greeting v1.0.0", await user.SucceedAsync("package", "search", "greeting"), StringComparison.Ordinal);

        var app = user.CreateProject("demo", "application", App);
        var manifest = await File.ReadAllTextAsync(Path.Combine(app, "vela.toml"));
        Assert.Contains("vela package trust", await user.FailAsync("package", "add", "acme.greeting@^1.0.0", app), StringComparison.Ordinal);
        Assert.Equal(manifest, await File.ReadAllTextAsync(Path.Combine(app, "vela.toml")));

        var fingerprint = (await registry.GetJsonAsync("api/v1/site")).GetProperty("tufRootFingerprint").GetString()!;
        Assert.Contains(fingerprint, await user.FailAsync("package", "trust"), StringComparison.Ordinal);
        Assert.Contains("Nothing was trusted", await user.FailAsync("package", "trust", "--fingerprint", new string('a', 64)), StringComparison.Ordinal);
        await user.SucceedAsync("package", "trust", "--source", source, "--fingerprint", fingerprint);
        await user.SucceedAsync("package", "add", "Acme.Greeting@^1.0.0", app);
        Assert.Contains($"acme.greeting = {{ version = \"^1.0.0\", source = \"{source}\" }}", await File.ReadAllTextAsync(Path.Combine(app, "vela.toml")), StringComparison.Ordinal);
        Assert.Equal([("acme.greeting", "1.0.0"), ("acme.numbers", "1.0.0")], Locked(app));
        Assert.Contains("42", await user.SucceedAsync("run", app), StringComparison.Ordinal);

        // A newer version does not change a project until it asks for it, also on a computer with an empty cache.
        await PublishAsync(author, "Acme.Greeting", "1.1.0", GreetingSource(100), "acme.numbers = \"^1.0.0\"");
        Directory.Delete(user.CachePath, recursive: true);
        Assert.Contains("vela package restore", await user.FailAsync("check", app), StringComparison.Ordinal);
        await user.SucceedAsync("package", "restore", app);
        Assert.Contains(("acme.greeting", "1.0.0"), Locked(app));
        Assert.Contains("update available", await user.SucceedAsync("package", "outdated", app), StringComparison.Ordinal);
        Assert.Contains("v1.0.0 -> v1.1.0", await user.SucceedAsync("package", "update", app), StringComparison.Ordinal);
        Assert.Contains("142", await user.SucceedAsync("run", app), StringComparison.Ordinal);

        // An unlisted version keeps working where it is locked and is not chosen anywhere else.
        await Browser.SucceedAsync(ana.PutAsync("api/v1/packages/acme.greeting/1.1.0/listing", new { listed = false }));
        Directory.Delete(user.CachePath, recursive: true);
        await user.SucceedAsync("package", "restore", app);
        Assert.Contains(("acme.greeting", "1.1.0"), Locked(app));
        var other = user.CreateProject("other", "application", App);
        await user.SucceedAsync("package", "add", "acme.greeting@^1.0.0", other);
        Assert.Contains(("acme.greeting", "1.0.0"), Locked(other));
        Assert.Contains("v1.1.0", await user.SucceedAsync("package", "restore", "acme.greeting", "--version", "1.1.0"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADefaultRegistryWithAPasswordIsExplainedWithoutRepeatingIt()
    {
        using var user = VelaCommand.Create();
        user.Environment["VELA_REGISTRY_SOURCE"] = "https://someone:hidden-word@registry.example/v3/index.json";

        var refusal = await user.FailAsync("package", "search", "greeting");
        var warning = await user.SucceedAsync("package", "source", "https://registry.example/v3/index.json");

        Assert.Contains("comes from VELA_REGISTRY_SOURCE", refusal, StringComparison.Ordinal);
        Assert.Contains("VELA_REGISTRY_SOURCE is set to an address with a user name or a password", warning, StringComparison.Ordinal);
        Assert.DoesNotContain("hidden-word", refusal + warning, StringComparison.Ordinal);
    }

    /// <summary>Somebody who controls the registry has its signing key, so only the lock file notices another archive.</summary>
    [Fact]
    public async Task ALockedArchiveIsNotReplacedByAnotherThatTheRegistrySigned()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        using var user = VelaCommand.Create();
        using var other = VelaCommand.Create();
        var source = registry.Address + "v3/index.json";
        var fingerprint = (await registry.GetJsonAsync("api/v1/site")).GetProperty("tufRootFingerprint").GetString()!;
        foreach (var command in new[] { user, other })
        {
            command.Environment["VELA_REGISTRY_SOURCE"] = source;
            command.Environment["VELA_API_KEY"] = await ana.CreateKeyAsync();
            await command.SucceedAsync("package", "trust", "--fingerprint", fingerprint);
        }

        await PublishAsync(user, "acme.numbers", "1.0.0", "fn numbers_two() -> Int { return 2; }");
        await PublishAsync(user, "acme.greeting", "1.0.0", GreetingSource(0), "acme.numbers = \"^1.0.0\"");
        var app = user.CreateProject("demo", "application", App);
        await user.SucceedAsync("package", "add", "acme.greeting@^1.0.0", app);
        var lockPath = Path.Combine(app, "vela.lock");
        var locked = await File.ReadAllTextAsync(lockPath);
        var original = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(Archive(user, "acme.greeting", "acme.greeting", "1.0.0"))));
        Assert.Contains($"\"ArchiveHash\": \"{original}\"", locked, StringComparison.Ordinal);
        await user.SucceedAsync("package", "restore", app, "--locked");

        // A lock from before the hash existed stays valid. --locked refuses it, a check leaves it, and a restore completes it.
        await File.WriteAllLinesAsync(lockPath, WithoutHashes(locked));
        Assert.Contains("no archive hash for 'acme.numbers'", await user.FailAsync("package", "restore", app, "--locked"), StringComparison.Ordinal);
        await user.SucceedAsync("check", app);
        Assert.DoesNotContain("ArchiveHash", await File.ReadAllTextAsync(lockPath), StringComparison.Ordinal);
        await user.SucceedAsync("package", "restore", app);
        Assert.Equal(locked, await File.ReadAllTextAsync(lockPath));

        // The registry now has another archive for the same version, with a valid signature.
        var changed = await ReplaceArchiveAsync(registry, user, "acme.greeting", GreetingSource(1000));
        var cleanCache = Path.Combine(user.Root, "clean-cache");
        foreach (var (arguments, cache) in new[]
        {
            (new[] { "package", "restore", app }, cleanCache),
            (["package", "restore", app, "--locked"], cleanCache),
            (["package", "update", app], user.CachePath)
        })
        {
            user.Environment["VELA_CACHE_DIR"] = cache;
            var refusal = await user.FailAsync(arguments);
            Assert.Contains("another archive for 'acme.greeting' 1.0.0 than vela.lock records", refusal, StringComparison.Ordinal);
            Assert.Contains(changed, refusal, StringComparison.Ordinal);
            Assert.Contains("delete the entry of 'acme.greeting' from vela.lock", refusal, StringComparison.Ordinal);
        }

        // The copy in the cache was not lost: a restore uses the archive of the lock, not the new one.
        await user.SucceedAsync("package", "restore", app, "--locked");
        Assert.Contains("42", await user.SucceedAsync("run", app), StringComparison.Ordinal);

        // Changing only the range asks the registry again, and does not avoid the check.
        var manifest = await File.ReadAllTextAsync(Path.Combine(app, "vela.toml"));
        await File.WriteAllTextAsync(Path.Combine(app, "vela.toml"), manifest.Replace("^1.0.0", ">=1.0.0", StringComparison.Ordinal));
        Assert.Contains("another archive", await user.FailAsync("package", "restore", app), StringComparison.Ordinal);
        await File.WriteAllTextAsync(Path.Combine(app, "vela.toml"), manifest);

        // A build does not use a copy that another project restored from the changed registry either.
        var otherApp = other.CreateProject("demo", "application", App);
        await other.SucceedAsync("package", "add", "acme.greeting@^1.0.0", otherApp);
        Assert.Contains("1042", await other.SucceedAsync("run", otherApp), StringComparison.Ordinal);
        await File.WriteAllTextAsync(Path.Combine(otherApp, "vela.lock"), locked);
        Assert.Contains("does not come from the archive that vela.lock records", await other.FailAsync("check", otherApp), StringComparison.Ordinal);

        Assert.Equal(locked, await File.ReadAllTextAsync(lockPath));
        var entries = JsonNode.Parse(locked)!;
        entries["Packages"]!.AsArray().RemoveAll(static entry => entry!["Name"]!.GetValue<string>() == "acme.greeting");
        await File.WriteAllTextAsync(lockPath, entries.ToJsonString());
        await user.SucceedAsync("package", "restore", app);
        Assert.Contains(changed, await File.ReadAllTextAsync(lockPath), StringComparison.Ordinal);
        Assert.Contains("1042", await user.SucceedAsync("run", app), StringComparison.Ordinal);
    }

    /// <summary>A clean checkout on a computer that has the packages, with no network or with the registry down.</summary>
    [Fact]
    public async Task ALockedProjectIsRestoredWithoutTheRegistry()
    {
        using var user = VelaCommand.Create();
        string app;
        await using (var registry = await RegistryFixture.CreateAsync())
        {
            using var ana = await registry.SignUpAsync("ana");
            user.Environment["VELA_REGISTRY_SOURCE"] = registry.Address + "v3/index.json";
            user.Environment["VELA_API_KEY"] = await ana.CreateKeyAsync();
            await user.SucceedAsync("package", "trust", "--fingerprint", (await registry.GetJsonAsync("api/v1/site")).GetProperty("tufRootFingerprint").GetString()!);
            await PublishAsync(user, "acme.numbers", "1.0.0", "fn numbers_two() -> Int { return 2; }");
            await PublishAsync(user, "acme.greeting", "1.0.0", GreetingSource(0), "acme.numbers = \"^1.0.0\"");
            app = user.CreateProject("demo", "application", App);
            await user.SucceedAsync("package", "add", "acme.greeting@^1.0.0", app);
        }

        var locked = await File.ReadAllTextAsync(Path.Combine(app, "vela.lock"));
        await user.SucceedAsync("package", "restore", app);
        await user.SucceedAsync("package", "restore", app, "--locked", "--offline");

        // Somebody edits the shared copy, for example while debugging. No program is built with it, and a restore repairs it.
        var source = Path.Combine(CopyOf("acme.numbers"), "src", "lib.vela");
        await File.WriteAllTextAsync(source, "fn numbers_two() -> Int { return 3; }");
        var refusal = await user.FailAsync("run", app);
        Assert.Contains("The copy of 'acme.numbers' 1.0.0 in the package cache is not the one that was restored", refusal, StringComparison.Ordinal);
        Assert.Contains("vela package restore", refusal, StringComparison.Ordinal);
        await user.SucceedAsync("package", "restore", app, "--offline");
        Assert.Contains("42", await user.SucceedAsync("run", app), StringComparison.Ordinal);
        Assert.Equal(locked, await File.ReadAllTextAsync(Path.Combine(app, "vela.lock")));

        // Whoever no longer trusts a registry does not go on with what it signed.
        var (trust, aside) = (Path.Combine(user.Home, "trust"), Path.Combine(user.Home, "trust-before"));
        Directory.Move(trust, aside);
        Assert.Contains(
            "was not verified with the root that you trust now", await user.FailAsync("package", "restore", app, "--locked", "--offline"), StringComparison.Ordinal);
        Directory.Move(aside, trust);
        Assert.Contains(
            "could not be read", await user.FailAsync("package", "restore", app, "--offline", "--trusted-root", Path.Combine(user.Root, "missing.json")), StringComparison.Ordinal);

        Directory.Delete(CopyOf("acme.numbers"), recursive: true);
        var missing = await user.FailAsync("package", "restore", app, "--offline");
        Assert.Contains("'acme.numbers' version '1.0.0'", missing, StringComparison.Ordinal);
        Assert.Contains("without --offline", missing, StringComparison.Ordinal);
        Assert.DoesNotContain("--offline", await user.FailAsync("package", "restore", app), StringComparison.Ordinal);

        string CopyOf(string package) => Path.GetDirectoryName(Assert.Single(
            Directory.EnumerateFiles(user.CachePath, "vela.toml", SearchOption.AllDirectories), file => file.Contains(package, StringComparison.Ordinal)))!;
    }

    [Fact]
    public async Task TheUserSeesWhyAPackageIsNotAtItsNewestVersion()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        using var user = VelaCommand.Create();
        user.Environment["VELA_REGISTRY_SOURCE"] = registry.Address + "v3/index.json";
        user.Environment["VELA_API_KEY"] = await ana.CreateKeyAsync();
        await user.SucceedAsync("package", "trust", "--fingerprint", (await registry.GetJsonAsync("api/v1/site")).GetProperty("tufRootFingerprint").GetString()!);
        await PublishAsync(user, "acme.numbers", "1.2.0", "fn numbers_two() -> Int { return 2; }");
        await PublishAsync(user, "acme.numbers", "1.5.0", "fn numbers_two() -> Int { return 2; }");
        await PublishAsync(user, "acme.greeting", "1.0.0", GreetingSource(0), "acme.numbers = \"~1.2.0\"");
        var app = user.CreateProject("demo", "application", App);
        const string Reason = "acme.numbers is at v1.2.0, because 'acme.greeting' needs ~1.2.0";

        Assert.Contains("added acme.numbers v1.5.0 (^1.0.0)", await user.SucceedAsync("package", "add", "acme.numbers@^1.0.0", app), StringComparison.Ordinal);
        Assert.Contains(Reason, await user.SucceedAsync("package", "add", "acme.greeting", app), StringComparison.Ordinal);
        Assert.Contains(Reason, await user.SucceedAsync("package", "update", app), StringComparison.Ordinal);
        Assert.Contains("acme.numbers v1.2.0 already declared (^1.0.0)", await user.SucceedAsync("package", "add", "acme.numbers@^1.0.0", app), StringComparison.Ordinal);

        // Nothing changes when the lock file has the version already.
        Assert.DoesNotContain("because", await user.SucceedAsync("package", "restore", app), StringComparison.Ordinal);
        Assert.Contains("42", await user.SucceedAsync("run", app), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnUnlistedVersionThatOnlyAnExcludedPackageNamesIsNotChosen()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        using var user = VelaCommand.Create();
        user.Environment["VELA_REGISTRY_SOURCE"] = registry.Address + "v3/index.json";
        user.Environment["VELA_API_KEY"] = await ana.CreateKeyAsync();
        await user.SucceedAsync("package", "trust", "--fingerprint", (await registry.GetJsonAsync("api/v1/site")).GetProperty("tufRootFingerprint").GetString()!);
        const string Library = "fn acme_value() -> Int { return 2; }";
        await PublishAsync(user, "acme.beta", "1.4.0", Library);
        await PublishAsync(user, "acme.alpha", "1.2.0", Library, "acme.beta = \"1.4.0\"");
        await PublishAsync(user, "acme.alpha", "1.3.0", Library);
        await PublishAsync(user, "acme.beta", "2.0.0", Library, "acme.alpha = \"1.2.0\"");
        await Browser.SucceedAsync(ana.PutAsync("api/v1/packages/acme.alpha/1.2.0/listing", new { listed = false }));

        // acme.beta 2.0.0 names the unlisted acme.alpha 1.2.0, which excludes that acme.beta. Neither stays.
        var app = user.CreateProject("demo", "application", "fn main() -> Int { return 0; }\n");
        await user.SucceedAsync("package", "add", "acme.alpha@^1.0.0", app);
        await user.SucceedAsync("package", "add", "acme.beta@>=1.0.0", app);

        Assert.Equal([("acme.alpha", "1.3.0"), ("acme.beta", "1.4.0")], Locked(app).Where(static entry => entry.Item1.StartsWith("acme.", StringComparison.Ordinal)).Order());
    }

    /// <summary>Follows docs/guides/publish-packages.md with the packages of examples/packages.</summary>
    [Fact]
    public async Task TheDocumentedExamplePackagesArePublishedAndConsumed()
    {
        await using var registry = await RegistryFixture.CreateAsync();
        using var ana = await registry.SignUpAsync("ana");
        using var user = VelaCommand.Create();
        user.Environment["VELA_API_KEY"] = await ana.CreateKeyAsync("examples.*");
        user.Environment["VELA_REGISTRY_SOURCE"] = registry.Address + "v3/index.json";
        var (library, shop) = (CopyExample(user, "receipt-text"), CopyExample(user, "shop-receipt"));
        const string Receipt = "Coffee .............2.50 Vela book .........19.05 Total .............21.55";

        Assert.Contains("2 passed", await user.SucceedAsync("test", library), StringComparison.Ordinal);
        Assert.Contains(Receipt, await user.SucceedAsync("run", shop), StringComparison.Ordinal);
        await user.SucceedAsync("package", "pack", library);
        await user.SucceedAsync("package", "push", Path.Combine(library, "artifacts", "examples.receipt.1.0.0.vpkg"));
        var page = await registry.GetJsonAsync("api/v1/packages/examples.receipt");
        Assert.Equal("Receipt text", page.GetProperty("title").GetString());
        Assert.True(page.GetProperty("hasIcon").GetBoolean());
        Assert.StartsWith("# Receipt text", page.GetProperty("latest").GetProperty("readme").GetString(), StringComparison.Ordinal);

        var fingerprint = (await registry.GetJsonAsync("api/v1/site")).GetProperty("tufRootFingerprint").GetString()!;
        await user.SucceedAsync("package", "trust", "--fingerprint", fingerprint);
        await user.SucceedAsync("package", "remove", "examples.receipt", shop);
        await user.SucceedAsync("package", "add", "examples.receipt@^1.0.0", shop);
        Directory.Delete(library, recursive: true);
        Assert.Equal([("examples.receipt", "1.0.0")], Locked(shop));
        Assert.Contains(Receipt, await user.SucceedAsync("run", shop), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AStaticFeedBelowASubPathServesTheSameCommandsButPush()
    {
        using var user = VelaCommand.Create();
        using var author = VelaCommand.Create();
        var archives = Path.Combine(author.Root, "archives");
        foreach (var (name, version, source, dependencies) in new[]
        {
            ("acme.numbers", "1.0.0", "fn numbers_two() -> Int { return 2; }", ""),
            ("acme.greeting", "1.0.0", GreetingSource(0), "acme.numbers = \"^1.0.0\""),
            ("acme.greeting", "2.0.0-rc.1", GreetingSource(1), "acme.numbers = \"^1.0.0\"")
        })
        {
            await author.SucceedAsync("package", "pack", author.CreateProject(name, "source-library", source, dependencies, version: version), "--output", archives);
        }

        var site = Path.Combine(author.Root, "site");
        await using var host = await StartStaticHostAsync(site);
        var address = host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        var publicUrl = address + "/vela-packages-io/registry/v3/";
        var (feed, index) = (Path.Combine(site, "vela-packages-io", "registry", "v3"), publicUrl + "index.json");
        Directory.CreateDirectory(Path.GetDirectoryName(feed)!);
        await ExportAsync(archives, feed, publicUrl);
        var app = user.CreateProject("demo", "application", App);
        Assert.Contains("VELA_ALLOW_UNSIGNED", await user.FailAsync("package", "add", "acme.greeting", app, "--source", index), StringComparison.Ordinal);
        await user.SucceedAsync("package", "add", "acme.greeting", app, "--source", index, "--allow-unsigned");

        // Without a range, an update stays in the versions that are compatible with the one that was added.
        Assert.Contains("acme.greeting = { version = \"^1.0.0\"", await File.ReadAllTextAsync(Path.Combine(app, "vela.toml")), StringComparison.Ordinal);
        Assert.Contains("VELA_ALLOW_UNSIGNED", await user.FailAsync("check", app), StringComparison.Ordinal);
        user.Environment["VELA_ALLOW_UNSIGNED"] = "1";
        await user.SucceedAsync("check", app);
        user.Environment.Clear();

        var trust = Path.Combine(author.Root, "trust");
        Assert.Equal(0, await RegistryCommands.RunAsync(["init-trust", "--out", trust], TextReader.Null, TextWriter.Null, TextWriter.Null));
        var report = await ExportAsync(archives, feed, publicUrl, "--keys", Path.Combine(trust, "keys"));
        var fingerprint = report[(report.LastIndexOf(' ') + 1)..].Trim();
        Assert.Contains("vela package trust", await user.FailAsync("package", "restore", app), StringComparison.Ordinal);
        await user.SucceedAsync("package", "trust", "--source", index, "--fingerprint", fingerprint);
        await user.SucceedAsync("package", "restore", app);
        Assert.Equal([("acme.greeting", "1.0.0"), ("acme.numbers", "1.0.0")], Locked(app));
        await user.SucceedAsync("check", app);
        var search = await user.SucceedAsync("package", "search", "GREET", "--source", index);
        Assert.Contains("acme.greeting v1.0.0 (SourceLibrary)", search, StringComparison.Ordinal);
        Assert.Contains("versions: 2.0.0-rc.1, 1.0.0", search, StringComparison.Ordinal);
        Assert.Contains("1 package(s) matched", search, StringComparison.Ordinal);
        var refused = await user.FailAsync("package", "push", Path.Combine(archives, "acme.greeting.1.0.0.vpkg"), "--source", index, "--api-key", "none");
        Assert.Contains("read-only", refused, StringComparison.Ordinal);
    }

    private static string GreetingSource(int extra) =>
        $"include acme.numbers as numbers;\n\nfn greeting_total(value: Int) -> Int {{ return value + numbers.two() + {extra}; }}\n";

    private static string CopyExample(VelaCommand user, string name)
    {
        var source = VelaCommand.RepositoryPath("examples", "packages", name);
        var target = Path.Combine(user.Root, "examples", name);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var path = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(file, path);
        }

        return target;
    }

    private static string Archive(VelaCommand author, string project, string name, string version) =>
        Path.Combine(author.Root, "projects", project + "-" + version, "artifacts", $"{name}.{version}.vpkg");

    private static async Task PublishAsync(VelaCommand author, string name, string version, string source, string dependencies = "")
    {
        await author.SucceedAsync("package", "pack", author.CreateProject(name, "source-library", source, dependencies, version: version));
        await author.SucceedAsync("package", "push", Archive(author, name, name.ToLowerInvariant(), version));
    }

    private static List<string> WithoutHashes(string locked)
    {
        // The hash is the last member of an entry, so the comma before it goes too.
        var lines = locked.TrimEnd('\n').Split('\n').ToList();
        for (var index = lines.Count - 1; index > 0; index--)
        {
            if (lines[index].Contains("ArchiveHash", StringComparison.Ordinal))
            {
                lines.RemoveAt(index);
                lines[index - 1] = lines[index - 1].TrimEnd(',');
            }
        }

        return lines;
    }

    /// <summary>Changes the archive of a published version in the data of the registry and lets the server sign it.</summary>
    private static async Task<string> ReplaceArchiveAsync(RegistryFixture registry, VelaCommand author, string name, string source)
    {
        var project = author.CreateProject(name, "source-library", source, "acme.numbers = \"^1.0.0\"");
        await author.SucceedAsync("package", "pack", project);
        var content = await File.ReadAllBytesAsync(Archive(author, name, name, "1.0.0"));
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(content));
        await registry.Services.GetRequiredService<RegistryDatabase>().WriteAsync(session => session.Execute(
            "UPDATE versions SET sha256 = $sha256, size = $size WHERE package_id = (SELECT id FROM packages WHERE name = $name)",
            ("$sha256", sha256), ("$size", content.Length), ("$name", name)));
        await File.WriteAllBytesAsync(Path.Combine(registry.DataPath, "packages", name, "1.0.0", PackagePublisher.ArchiveFile), content);
        await registry.RestartAsync();
        return sha256;
    }

    private static (string, string)[] Locked(string project)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(project, "vela.lock")));
        return document.RootElement.GetProperty("Packages").EnumerateArray()
            .Where(static package => package.GetProperty("Path").GetString() == "registry")
            .Select(static package => (package.GetProperty("Name").GetString()!, package.GetProperty("Version").GetString()!))
            .ToArray();
    }

    private static async Task<string> ExportAsync(string packages, string output, string publicUrl, params string[] more)
    {
        var (written, error) = (new StringWriter(), new StringWriter());
        string[] arguments = ["export-static", "--packages", packages, "--out", output, "--public-url", publicUrl, .. more];
        Assert.True(await RegistryCommands.RunAsync(arguments, TextReader.Null, written, error) == 0, error.ToString());
        return written.ToString().Trim();
    }

    /// <summary>Behaves like GitHub Pages: files only, an HTML page with status 404 for the rest, and no meaning for queries.</summary>
    private static async Task<WebApplication> StartStaticHostAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(directory), ServeUnknownFileTypes = true });
        app.Run(static context =>
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return context.Response.WriteAsync("<html>There isn't a GitHub Pages site here.</html>");
        });
        await app.StartAsync();
        return app;
    }
}
