using Vela.Core.Diagnostics;
using Vela.Core.Parsing;
using Vela.Core.Source;

namespace Vela.Backend;

/// <summary>Contains compiler output for one Vela source document.</summary>
public sealed record VelaCompilation(
    SourceText Source,
    ParseResult ParseResult,
    IReadOnlyList<Diagnostic> Diagnostics,
    string? GeneratedSource,
    VelaSourceBundle? SourceBundle = null,
    bool RequiresGui = false,
    bool RequiresHttp = false,
    bool RequiresGrpc = false,
    bool RequiresSqlite = false,
    bool RequiresPostgres = false,
    Semantics.VelaSemanticModel? SemanticModel = null)
{
    public IReadOnlyList<VelaNuGetReference> NuGet { get; init; } = [];

    /// <summary>The validated SDK lock input for the requested target, if the project opted in.</summary>
    public string? NuGetLock { get; init; }

    /// <summary>Whether the SDK writes a new lock instead of enforcing one. Only the first build of a target and 'vela nuget-lock' do it.</summary>
    internal bool GenerateNuGetLock { get; init; }

    public Semantics.VelaIntermediate? Intermediate { get; init; }

    public bool RequiresDuckDb { get; init; }

    public bool RequiresYaml { get; init; }

    public bool RequiresApp { get; init; }

    public bool HasErrors => Diagnostics.Any(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

    /// <summary>Use the managed runtime by default for programs whose dependencies determine AOT support.</summary>
    public bool RequiresFrameworkDependentPublish => RequiresGui || RequiresDuckDb || NuGet.Count != 0;

    /// <summary>A requested mode must be honored or fail with an SDK diagnostic, never silently downgraded.</summary>
    public ExecutableMode ResolvePublishMode(ExecutableMode requested) => ResolvePublishMode((ExecutableMode?)requested);

    /// <summary>Determine the default before launching the SDK. An explicit mode always takes precedence.</summary>
    public ExecutableMode ResolvePublishMode(ExecutableMode? requested) =>
        requested ?? (RequiresFrameworkDependentPublish || RequiresHttp ? ExecutableMode.FrameworkDependent : ExecutableMode.NativeAot);

    /// <summary>Whether an application of <c>vela.core.app</c> can open connections: it sends requests, or shows images whose address can be remote.</summary>
    public bool AppUsesNetwork => GeneratedSource is { } source && (source.Contains("VelaApp.RequestAsync(", StringComparison.Ordinal) || HasRemoteImage(source));

    /// <summary>Whether an application of <c>vela.core.app</c> asks if there is a connection.</summary>
    public bool AppReadsConnection => GeneratedSource?.Contains("VelaApp.IsOnline(", StringComparison.Ordinal) == true;

    private static bool HasRemoteImage(string source)
    {
        const string Call = "VelaView.Image(";
        for (var at = source.IndexOf(Call, StringComparison.Ordinal); at >= 0; at = source.IndexOf(Call, at + Call.Length, StringComparison.Ordinal))
        {
            // Only a literal shows where the image is. Any other expression can be an address of the network.
            var argument = source.AsSpan(at + Call.Length);
            if (argument is not ['"', ..] || argument[1..].StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Replaces the full path of each source file in the messages of the program, because what is published must not
    /// show the folders of the computer that built it. Files below the folder of the program keep their relative path.
    /// </summary>
    internal VelaCompilation WithoutLocalPaths()
    {
        if (GeneratedSource is null)
        {
            return this;
        }

        var root = Path.GetDirectoryName(Source.FilePath);
        var generated = GeneratedSource;
        foreach (var path in SourceBundle?.FilePaths ?? [Source.FilePath])
        {
            var name = Path.GetFileName(path);
            if (name == path)
            {
                continue;
            }

            if (!string.IsNullOrEmpty(root) && path.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                && path.AsSpan(root.Length) is [var separator, ..] && separator is '/' or '\\')
            {
                name = path[(root.Length + 1)..].Replace('\\', '/');
            }

            generated = generated.Replace($"\"{CSharpEmitter.EscapeText(path)}:", $"\"{CSharpEmitter.EscapeText(name)}:", StringComparison.Ordinal);
        }

        return this with { GeneratedSource = generated };
    }

    /// <summary>Gets a diagnostic with the physical source document that owns its location.</summary>
    public VelaMappedDiagnostic MapDiagnostic(Diagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        return SourceBundle?.MapDiagnostic(diagnostic) ?? new VelaMappedDiagnostic(Source, diagnostic);
    }
}
