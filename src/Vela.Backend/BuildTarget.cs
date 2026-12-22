using System.Runtime.InteropServices;

namespace Vela.Backend;

/// <summary>Represents a runtime target selected for publishing a Vela application.</summary>
/// <param name="RuntimeIdentifier">The .NET runtime identifier, such as <c>win-x64</c> or <c>browser-wasm</c>.</param>
/// <param name="IsHostTarget">Whether the target is the current host.</param>
public sealed record BuildTarget(string RuntimeIdentifier, bool IsHostTarget)
{
    /// <summary>Gets the operating-system family of the target: win, linux, osx, browser, wasi, or the raw RID prefix.</summary>
    public string OperatingSystem
    {
        get
        {
            var dash = RuntimeIdentifier.IndexOf('-', StringComparison.Ordinal);
            return dash < 0 ? RuntimeIdentifier : RuntimeIdentifier[..dash];
        }
    }

    /// <summary>Gets the CPU architecture of the target, after the last dash of the RID.</summary>
    public string Architecture
    {
        get
        {
            var dash = RuntimeIdentifier.LastIndexOf('-');
            return dash < 0 ? string.Empty : RuntimeIdentifier[(dash + 1)..];
        }
    }

    /// <summary>Gets whether the target runs on WebAssembly.</summary>
    public bool IsWebAssembly => OperatingSystem is "browser" or "wasi";

    /// <summary>Gets the executable file extension of the target, including the dot; empty when there is none.</summary>
    public string ExecutableExtension => OperatingSystem switch
    {
        "win" => ".exe",
        "browser" or "wasi" => ".wasm",
        _ => string.Empty
    };

    /// <summary>Returns the shared-library file name for <paramref name="sanitizedName"/> on this target.</summary>
    /// <param name="sanitizedName">The library base name without prefix or extension.</param>
    /// <returns>The platform file name.</returns>
    public string SharedLibraryFileName(string sanitizedName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sanitizedName);
        return OperatingSystem switch
        {
            "win" => sanitizedName + ".dll",
            "osx" => "lib" + sanitizedName + ".dylib",
            _ => "lib" + sanitizedName + ".so"
        };
    }
}

/// <summary>
/// Resolves Vela build targets, including the friendly aliases (<c>wasm32</c>, <c>windows</c>, ...) users
/// type instead of raw runtime identifiers, and describes which cross-targets a host can actually publish.
/// </summary>
public static class BuildTargetResolver
{
    /// <summary>Gets the token that requests the runtime target of the current host.</summary>
    public const string Auto = "auto";

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["windows"] = "win-x64",
        ["win"] = "win-x64",
        ["win64"] = "win-x64",
        ["linux"] = "linux-x64",
        ["macos"] = "osx-arm64",
        ["mac"] = "osx-arm64",
        ["osx"] = "osx-arm64",
        ["wasm"] = "browser-wasm",
        ["wasm32"] = "browser-wasm",
        ["webassembly"] = "browser-wasm",
        ["wasi"] = "wasi-wasm"
    };

    /// <summary>Gets the targets Vela documents and validates, in display order.</summary>
    public static IReadOnlyList<string> KnownRuntimeIdentifiers =>
    [
        "win-x64", "win-arm64",
        "linux-x64", "linux-arm64",
        "osx-x64", "osx-arm64",
        "browser-wasm", "wasi-wasm"
    ];

    /// <summary>Resolves an alias, an explicit runtime identifier, or the current host target.</summary>
    public static BuildTarget Resolve(string? target)
    {
        if (string.IsNullOrWhiteSpace(target) || string.Equals(target, Auto, StringComparison.OrdinalIgnoreCase))
        {
            return new BuildTarget(RuntimeInformation.RuntimeIdentifier, true);
        }

        var trimmed = target.Trim();
        var rid = Aliases.TryGetValue(trimmed, out var alias) ? alias : trimmed;
        return new BuildTarget(rid, string.Equals(rid, RuntimeInformation.RuntimeIdentifier, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Gets the operating-system family of the current host, in RID terms.</summary>
    public static string HostOperatingSystem =>
        OperatingSystem.IsWindows() ? "win"
        : OperatingSystem.IsMacOS() ? "osx"
        : "linux";

    /// <summary>
    /// Describes whether Native AOT can publish <paramref name="target"/> from this host. Native AOT
    /// cross-compiles between architectures of one operating system (with the matching native toolchain)
    /// but never across operating systems. Browser AOT uses wasm-tools and WASI needs the
    /// <c>VELA_WASM_EXPERIMENTAL=1</c> opt-in.
    /// </summary>
    /// <param name="target">The resolved target.</param>
    /// <returns>Whether publishing is supported, and why not when it is not.</returns>
    public static (bool Supported, string Reason) NativeAotSupport(BuildTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.RuntimeIdentifier == "browser-wasm")
        {
            return (true, string.Empty);
        }

        if (target.IsWebAssembly)
        {
            return string.Equals(Environment.GetEnvironmentVariable("VELA_WASM_EXPERIMENTAL"), "1", StringComparison.Ordinal)
                ? (true, string.Empty)
                : (false, $"Target '{target.RuntimeIdentifier}' needs the experimental WebAssembly workload ('dotnet workload install wasm-experimental') and VELA_WASM_EXPERIMENTAL=1 to opt in.");
        }

        if (string.Equals(target.OperatingSystem, HostOperatingSystem, StringComparison.OrdinalIgnoreCase))
        {
            return (true, string.Empty);
        }

        return (false, $"Native AOT cannot cross operating systems: this host is '{HostOperatingSystem}' but the target is '{target.RuntimeIdentifier}'. Build on a '{target.OperatingSystem}' host, or publish with '--mode framework-dependent' (or 'single-file') to produce a portable artifact for {target.RuntimeIdentifier}.");
    }
}
