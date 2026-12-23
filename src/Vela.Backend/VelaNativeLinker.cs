using System.Diagnostics;

namespace Vela.Backend;

/// <summary>Finds the C++ linker of the system, which the .NET SDK needs to publish with Native AOT.</summary>
internal static class VelaNativeLinker
{
    private const string ProgramFilesVariable = "ProgramFiles(x86)";

    /// <summary>
    /// Lets the .NET SDK find Visual Studio. A script of Visual Studio enters the folder of its installer and starts
    /// <c>vswhere.exe</c> by name. That fails when the variable <c>NoDefaultCurrentDirectoryInExePath</c> exists, and the SDK then
    /// takes the error message for a part of the path to the linker.
    /// </summary>
    /// <param name="environment">The variables of the child process. This process keeps its own.</param>
    /// <param name="exists">Tells whether a file exists.</param>
    internal static void AddInstaller(IDictionary<string, string?> environment, Func<string, bool>? exists = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var programs = ProgramFiles(environment.TryGetValue(ProgramFilesVariable, out var value) ? value : null);
        var installer = InstallerDirectory(programs);
        if (!(exists ?? File.Exists)(Path.Combine(installer, "vswhere.exe")))
        {
            return;
        }

        environment[ProgramFilesVariable] = programs;
        environment["PATH"] = environment.TryGetValue("PATH", out var path) && !string.IsNullOrEmpty(path)
            ? path + Path.PathSeparator + installer
            : installer;
    }

    /// <summary>Returns the linker for programs of <paramref name="architecture"/> on this system, or null when there is none.</summary>
    /// <param name="architecture">The last part of a runtime identifier, such as <c>x64</c>.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    internal static async Task<string?> FindAsync(string architecture, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            // The SDK looks for the same names, and reads this variable as one of its properties.
            return Environment.GetEnvironmentVariable("CppCompilerAndLinker") is { Length: > 0 } chosen
                ? chosen
                : FindOnPath(Environment.GetEnvironmentVariable("PATH"), File.Exists, OperatingSystem.IsMacOS() ? ["clang"] : ["clang", "gcc"]);
        }

        if (string.Equals(Environment.GetEnvironmentVariable("IlcUseEnvironmentalTools"), "true", StringComparison.OrdinalIgnoreCase))
        {
            return "link.exe";
        }

        var search = Path.Combine(InstallerDirectory(ProgramFiles(Environment.GetEnvironmentVariable(ProgramFilesVariable))), "vswhere.exe");
        if (!File.Exists(search))
        {
            return null;
        }

        // The SDK asks the same.
        var start = new ProcessStartInfo(search,
            ["-latest", "-prerelease", "-products", "*", "-requires", "Microsoft.VisualStudio.Component.VC.Tools." + ToolsSuffix(architecture),
                "-property", "installationPath"])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true
        };
        using var process = Process.Start(start);
        if (process is null)
        {
            return null;
        }

        var output = await process.StandardOutput.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        return output.Trim() is { Length: > 0 } found ? found : null;
    }

    /// <summary>Says in one line what to install when <see cref="FindAsync"/> finds nothing.</summary>
    internal static string MissingMessage(string system, string architecture)
    {
        var install = system switch
        {
            "win" => "Install 'Build Tools for Visual Studio' from https://visualstudio.microsoft.com/downloads/ with the workload 'Desktop development with C++'"
                + (architecture == "arm64" ? " and the component 'MSVC Build Tools for ARM64'" : "")
                + ". This command does it from a terminal of the administrator: winget install -e --id Microsoft.VisualStudio.BuildTools --override \"--passive --wait --add Microsoft.VisualStudio.Workload.VCTools"
                + (architecture == "arm64" ? " --add Microsoft.VisualStudio.Component.VC.Tools.ARM64" : "")
                + " --includeRecommended\"",
            "osx" => "Install the command line tools of Xcode: xcode-select --install",
            _ => "Install clang: 'sudo apt-get install clang' on Debian and Ubuntu, 'sudo dnf install clang' on Fedora and RHEL, 'sudo apk add clang build-base' on Alpine"
        };
        return $"A native build for {architecture} needs a C++ linker, and this computer has none. {install}. "
            + "'vela run' and 'vela build --mode framework-dependent' work without it.";
    }

    /// <summary>Returns the first file of <paramref name="names"/> that is in a folder of <paramref name="path"/>, or null.</summary>
    internal static string? FindOnPath(string? path, Func<string, bool> exists, params ReadOnlySpan<string> names)
    {
        var folders = (path ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        foreach (var name in names)
        {
            foreach (var folder in folders)
            {
                var file = Path.Combine(folder, name);
                if (exists(file))
                {
                    return file;
                }
            }
        }

        return null;
    }

    private static string ToolsSuffix(string architecture) => architecture == "arm64" ? "ARM64" : "x86.x64";

    private static string ProgramFiles(string? variable) => string.IsNullOrEmpty(variable)
        ? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
        : variable;

    private static string InstallerDirectory(string programFiles) => Path.Combine(programFiles, "Microsoft Visual Studio", "Installer");
}
