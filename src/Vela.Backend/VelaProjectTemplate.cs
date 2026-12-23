using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Vela.Backend;

/// <summary>
/// Creates starter Vela projects for <c>vela new</c>. Templates are dependency-free, so a generated
/// project compiles and tests without copying files from this repository.
/// </summary>
public static partial class VelaProjectTemplate
{
    /// <summary>The built-in template names accepted by <see cref="Create"/>.</summary>
    public static IReadOnlyList<string> Names { get; } = ["console", "api", "library", "gui", "package", "app", "kernel", "realtime"];

    /// <summary>Creates a project from a built-in template.</summary>
    /// <param name="template">One of <see cref="Names"/>.</param>
    /// <param name="name">The project/package name; also used as the new directory name.</param>
    /// <param name="outputDirectory">The parent directory that will contain the project directory.</param>
    /// <returns>The created project directory.</returns>
    public static string Create(string template, string name, string outputDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(template);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        var normalizedTemplate = template.Trim().ToLowerInvariant();
        if (!Names.Contains(normalizedTemplate, StringComparer.Ordinal))
        {
            throw new VelaPackageException($"Unknown template '{template}'. Use one of: {string.Join(", ", Names)}.");
        }

        if (!ProjectNamePattern().IsMatch(name) || name is "." or "..")
        {
            throw new VelaPackageException($"Project name '{name}' is invalid. Use letters, digits, '.', '_' or '-', starting with a letter.");
        }

        var parent = Path.GetFullPath(outputDirectory);
        var projectRoot = Path.Combine(parent, name);
        if (Directory.Exists(projectRoot) && Directory.EnumerateFileSystemEntries(projectRoot).Any())
        {
            throw new VelaPackageException($"Directory '{projectRoot}' already exists and is not empty.");
        }

        if (normalizedTemplate == "app" && name.Length > 36)
        {
            throw new VelaPackageException("An app title can contain at most 36 characters.");
        }

        var packageName = name.ToLowerInvariant();
        var kind = normalizedTemplate switch
        {
            "library" => "library",
            "package" => "source-library",
            _ => "application"
        };
        var sourceFileName = normalizedTemplate is "library" or "package" ? "lib.vela" : "main.vela";
        var source = normalizedTemplate switch
        {
            "app" => PlatformSource("notes.vela"),
            "kernel" => PlatformSource("serial.vela"),
            "realtime" => PlatformSource("filter.vela"),
            "api" => ApiSource(),
            "library" => LibrarySource(packageName),
            "gui" => GuiSource(),
            "package" => PackageSource(packageName),
            _ => ConsoleSource()
        };

        Directory.CreateDirectory(Path.Combine(projectRoot, "src"));
        WriteFile(projectRoot, "vela.toml", $"[package]\nname = \"{packageName}\"\nversion = \"0.1.0\"\nkind = \"{kind}\"\n");
        WriteFile(projectRoot, Path.Combine("src", sourceFileName), source);
        if (normalizedTemplate == "app")
        {
            var id = "org.vela." + packageName.Replace('.', '_').Replace('-', '_');
            WriteFile(projectRoot, Path.Combine("src", "main.app.json"), PlatformSource("notes.app.json")
                .Replace("org.vela.notes", id, StringComparison.Ordinal)
                .Replace("\"Notes\"", $"\"{name}\"", StringComparison.Ordinal));
        }

        WriteFile(projectRoot, ".gitignore", "bin/\nobj/\n.vela/\nartifacts/\ncoverage/\n");
        WriteFile(projectRoot, "README.md", Readme(normalizedTemplate, name));
        return projectRoot;
    }

    private static void WriteFile(string projectRoot, string relativePath, string content)
    {
        var path = Path.Combine(projectRoot, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content.ReplaceLineEndings("\n"), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static string PlatformSource(string name)
    {
        using var stream = typeof(VelaProjectTemplate).Assembly.GetManifestResourceStream("Vela.Templates." + name)
            ?? throw new VelaPackageException($"Missing template resource {name}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static IReadOnlyList<string> PlatformTargets(string template) => template.Trim().ToLowerInvariant() switch
    {
        "app" => ["desktop", "web", "android"],
        "kernel" => ["kernel-x86"],
        "realtime" => ["realtime-avr", "realtime-x86"],
        _ => []
    };

    private static string Readme(string template, string name)
    {
        var targets = PlatformTargets(template);
        if (targets.Count != 0)
        {
            var commands = string.Join("\n", targets.Select(t => $"vela build . --target {t}"));
            if (template == "app")
            {
                return $"# {name}\n\nEdit `src/main.vela`. The title, the version and the color are in `src/main.app.json`.\n\n"
                    + $"```powershell\nvela test .\n{commands}\n```\n";
            }

            return $"# {name}\n\nEdit `src/main.vela` and build each target with the development CLI.\n\n```powershell\n{commands}\n```\n";
        }

        return $"""
        # {name}

        Created with `vela new {template} {name}`.

        ## Commands

        ```powershell
        vela check .
        vela test .
        vela run .
        vela watch .
        ```

        `vela run` applies to application templates; libraries build with `vela build .`.
        """;
    }

    private static string ConsoleSource() => """
        include vela.core;

        fn greet(name: Text) -> Text {
            return "Hello, " + name + "!";
        }

        fn main() -> Int {
            print(greet("Vela"));
            return 0;
        }

        @test
        fn test_greet() -> Void {
            assert greet("Ada") == "Hello, Ada!";
        }
        """;

    private static string ApiSource() => """
        include vela.core.http as http;
        include vela.core.console as console;

        fn main() -> Int {
            let server = http.create_server("127.0.0.1", 8080);
            http.use_swagger(server, "Vela API", "v1", "Starter API generated by Vela.");
            http.describe(server, "GET", "/health", "Health check", "Returns service health.", "System", "", "{\"ok\":true}", false);
            http.describe(server, "POST", "/echo", "Echo body", "Returns the request body unchanged.", "System", "{\"hello\":\"Vela\"}", "{\"hello\":\"Vela\"}", false);
            http.get(server, "/health", fn() -> Text {
                return "{\"ok\":true}";
            });
            http.post(server, "/echo", fn(body: Text) -> Text {
                return body;
            });
            console.write_line("Listening on http://127.0.0.1:8080/swagger");
            return http.run(server);
        }
        """;

    private static string LibrarySource(string packageName) => $$"""
        include vela.core;

        public ffi fn add(left: Int, right: Int) -> Int {
            return left + right;
        }

        public ffi fn label() -> Text {
            return "{{packageName}}";
        }
        """;

    private static string GuiSource() => """
        # Headless smoke runs: set VELA_UI_HEADLESS=1 before running.
        include vela.core.gui as gui;

        fn main() -> Int {
            return gui.run_hello_form(
                "Hello Form",
                "Greeting",
                "Message",
                "Hello World",
                "Show"
            );
        }
        """;

    private static string PackageSource(string packageName)
    {
        // Source packages export functions prefixed with the package's last name segment:
        // consumers call them as `alias.greet(...)` and the compiler looks up `<segment>_greet`.
        var segment = packageName.Split('.')[^1].Replace("-", "_", StringComparison.Ordinal);
        return $$"""
            fn {{segment}}_greet(name: Text) -> Text {
                return "Hello, " + name + "!";
            }

            @test
            fn test_greet() -> Void {
                assert {{segment}}_greet("Ada") == "Hello, Ada!";
            }
            """;
    }

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9._-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex ProjectNamePattern();
}
