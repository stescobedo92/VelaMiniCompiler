namespace Vela.Backend;

/// <summary>Controls how a generated Vela application is packaged.</summary>
public enum ExecutableMode
{
    NativeAot,
    SingleFile,
    FrameworkDependent
}

/// <summary>Controls whether a Vela compilation is published as an application or shared library.</summary>
public enum VelaArtifactKind
{
    /// <summary>Produces a host executable.</summary>
    Application,

    /// <summary>Produces a Native AOT shared library.</summary>
    SharedLibrary
}

/// <summary>Controls what the native compiler prefers when it cannot have both.</summary>
public enum NativeOptimization
{
    /// <summary>Produces the fastest program, which is about a tenth larger.</summary>
    Speed,

    /// <summary>Produces the smallest program.</summary>
    Size
}

/// <summary>Options used to turn generated C# into an executable artifact.</summary>
public sealed record BuildOptions(
    string ApplicationName,
    string OutputDirectory,
    string RuntimeIdentifier = BuildTargetResolver.Auto,
    ExecutableMode Mode = ExecutableMode.NativeAot,
    VelaArtifactKind ArtifactKind = VelaArtifactKind.Application)
{
    /// <summary>Export the application's linked LLVM input instead of the web deployment.</summary>
    public bool EmitApplicationBitcode { get; init; }

    /// <summary>Use a windowed entry point for a desktop build on Windows.</summary>
    public bool Windowed { get; init; }

    /// <summary>Describes an application of <c>vela.core.app</c>. Without it, the name of the program is its title.</summary>
    public VelaAppInfo? App { get; init; }

    /// <summary>Gets what the native compiler prefers. Without a choice it is the speed.</summary>
    public NativeOptimization? Optimization { get; init; }

    /// <summary>
    /// Gets the oldest processor that a native program has to run on, such as <c>x86-64-v3</c>. Without it, the program
    /// runs on any processor of the target. <see cref="BuildTargetResolver.FindProcessorMistake"/> checks the name.
    /// </summary>
    public string? Processor { get; init; }

    /// <summary>The folder with the tools of the Android NDK. It is required by the targets <c>linux-bionic-arm64</c> and <c>linux-bionic-x64</c>.</summary>
    public string? AndroidTools { get; init; }
}

/// <summary>Describes the files and command output produced by a Vela build.</summary>
public sealed record BuildResult(
    bool Succeeded,
    string RuntimeIdentifier,
    string? ExecutablePath,
    string StandardOutput,
    string StandardError,
    string? LibraryPath = null,
    bool UpToDate = false)
{
    /// <summary>Gets the executable or shared library produced by a successful build.</summary>
    public string? PrimaryArtifactPath => ExecutablePath ?? LibraryPath;
}

/// <summary>Contains a shared-library build result and the manifest written beside it.</summary>
public sealed record VelaLibraryBuildResult(BuildResult Build, VelaAbiManifest? Manifest);
