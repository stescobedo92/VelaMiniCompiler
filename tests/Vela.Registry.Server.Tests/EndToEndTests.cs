using System.Text.Json;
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
        Assert.Contains("already exists", again, StringComparison.Ordinal);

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
