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

    private static readonly string Host = OperatingSystem.IsLinux()
        ? PortableLinuxIdentifier(RuntimeInformation.RuntimeIdentifier, RuntimeInformation.ProcessArchitecture)
        : RuntimeInformation.RuntimeIdentifier;

    /// <summary>
    /// Gets the runtime identifier that a Linux computer shares with the other distributions. The .NET that a distribution builds
    /// has an identifier of its own, such as <c>ubuntu.24.04-x64</c>, and there are no packages for it.
    /// </summary>
    internal static string PortableLinuxIdentifier(string identifier, Architecture architecture) =>
        identifier.StartsWith("linux-", StringComparison.Ordinal)
            ? identifier
            : $"{(identifier.StartsWith("alpine", StringComparison.Ordinal) ? "linux-musl" : "linux")}-{architecture.ToString().ToLowerInvariant()}";

    /// <summary>Resolves an alias, an explicit runtime identifier, or the current host target.</summary>
    public static BuildTarget Resolve(string? target)
    {
        if (string.IsNullOrWhiteSpace(target) || string.Equals(target, Auto, StringComparison.OrdinalIgnoreCase))
        {
            return new BuildTarget(Host, true);
        }

        var trimmed = target.Trim();
        var rid = Aliases.TryGetValue(trimmed, out var alias) ? alias : trimmed;
        return new BuildTarget(rid, string.Equals(rid, Host, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Gets the names of processors that a native build accepts. The last one is the processor of this computer.</summary>
    public static IReadOnlyList<string> KnownProcessors => ["x86-64-v2", "x86-64-v3", "x86-64-v4", "native"];

    /// <summary>Says why a native build for <paramref name="target"/> cannot use the instructions of <paramref name="processor"/>.</summary>
    /// <returns>The reason, or null when it can.</returns>
    public static string? FindProcessorMistake(BuildTarget target, string processor)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(processor);
        if (!KnownProcessors.Contains(processor))
        {
            return $"The processor '{processor}' is unknown. Use {string.Join(", ", KnownProcessors.Take(KnownProcessors.Count - 1))} or {KnownProcessors[^1]}.";
        }

        return processor == "native"
            ? target.IsHostTarget ? null : $"The processor 'native' is the one of this computer, and the target is '{target.RuntimeIdentifier}'."
            : target.Architecture == "x64" ? null : $"The processor '{processor}' needs a target for x64, and the target is '{target.RuntimeIdentifier}'.";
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
