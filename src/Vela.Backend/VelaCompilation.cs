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

    /// <summary>Only an explicit nuget-lock command can regenerate a dependency graph.</summary>
    internal bool GenerateNuGetLock { get; init; }

    public Semantics.VelaIntermediate? Intermediate { get; init; }

    public bool RequiresDuckDb { get; init; }

    public bool RequiresYaml { get; init; }

    public bool HasErrors => Diagnostics.Any(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

    /// <summary>Use the managed runtime by default for programs whose dependencies determine AOT support.</summary>
    public bool RequiresFrameworkDependentPublish => RequiresGui || RequiresDuckDb || NuGet.Count != 0;

    /// <summary>A requested mode must be honored or fail with an SDK diagnostic, never silently downgraded.</summary>
    public ExecutableMode ResolvePublishMode(ExecutableMode requested) => ResolvePublishMode((ExecutableMode?)requested);

    /// <summary>Determine the default before launching the SDK. An explicit mode always takes precedence.</summary>
    public ExecutableMode ResolvePublishMode(ExecutableMode? requested) =>
        requested ?? (RequiresFrameworkDependentPublish || RequiresHttp ? ExecutableMode.FrameworkDependent : ExecutableMode.NativeAot);

    /// <summary>Gets a diagnostic with the physical source document that owns its location.</summary>
    public VelaMappedDiagnostic MapDiagnostic(Diagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        return SourceBundle?.MapDiagnostic(diagnostic) ?? new VelaMappedDiagnostic(Source, diagnostic);
    }
}
