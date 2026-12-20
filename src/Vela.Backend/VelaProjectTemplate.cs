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
    public static IReadOnlyList<string> Names { get; } = ["console", "api", "library", "gui", "package"];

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
            "api" => ApiSource(),
            "library" => LibrarySource(packageName),
            "gui" => GuiSource(),
            "package" => PackageSource(packageName),
            _ => ConsoleSource()
        };

        Directory.CreateDirectory(Path.Combine(projectRoot, "src"));
        WriteFile(projectRoot, "vela.toml", $"[package]\nname = \"{packageName}\"\nversion = \"0.1.0\"\nkind = \"{kind}\"\n");
        WriteFile(projectRoot, Path.Combine("src", sourceFileName), source);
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

    private static string Readme(string template, string name) => $"""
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
            http.get(server, "/health", fn() -> Text {
                return "{\"ok\":true}";
            });
            http.post(server, "/echo", fn(body: Text) -> Text {
                return body;
            });
            console.write_line("Listening on http://127.0.0.1:8080");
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
