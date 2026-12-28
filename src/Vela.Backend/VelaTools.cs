using Vela.Runtime;

namespace Vela.Backend;

/// <summary>
/// Finds the programs that the compiler starts. It always starts them by their absolute path, so the operating system does
/// not search for them with rules of its own.
/// </summary>
internal static class VelaTools
{
    /// <summary>Returns the absolute path of <c>dotnet</c>.</summary>
    /// <exception cref="VelaPackageException">It is not in the folders of <c>PATH</c>.</exception>
    internal static string Dotnet()
    {
        // With "dotnet vela.dll" and "dotnet test", this process is already the program that the next command needs.
        if (Environment.ProcessPath is { } host && Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            return host;
        }

        return Find("dotnet") ?? throw new VelaPackageException("dotnet is unavailable. Check your PATH and .NET SDK installation.");
    }

    /// <summary>
    /// Returns the absolute path of a program, or null when it does not exist. A name without a folder is searched only in the
    /// absolute folders of <c>PATH</c> and, on Windows, beside this program.
    /// </summary>
    /// <param name="program">A name, or a path that the user chose.</param>
    internal static string? Find(string program)
    {
        // Windows completes a name without an extension only with .exe when it starts a program.
        var found = VelaSystem.Which(OperatingSystem.IsWindows() && !Path.HasExtension(program) ? program + ".exe" : program);
        return found.HasValue ? found.Value : null;
    }
}
