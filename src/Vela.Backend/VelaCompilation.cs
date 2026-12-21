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

    public bool RequiresDuckDb { get; init; }

    public bool RequiresYaml { get; init; }

    public bool HasErrors => Diagnostics.Any(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

    /// <summary>Gets whether publish should avoid Native AOT for adapter-heavy hosts.</summary>
    public bool RequiresFrameworkDependentPublish => RequiresGui || RequiresGrpc || RequiresPostgres || RequiresDuckDb || NuGet.Count != 0;

    /// <summary>Returns the packaging mode actually used by the publisher.</summary>
    public ExecutableMode ResolvePublishMode(ExecutableMode requested) =>
        RequiresFrameworkDependentPublish && requested == ExecutableMode.NativeAot
            ? ExecutableMode.FrameworkDependent
            : requested;

    /// <summary>Gets a diagnostic with the physical source document that owns its location.</summary>
    public VelaMappedDiagnostic MapDiagnostic(Diagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        return SourceBundle?.MapDiagnostic(diagnostic) ?? new VelaMappedDiagnostic(Source, diagnostic);
    }
}
