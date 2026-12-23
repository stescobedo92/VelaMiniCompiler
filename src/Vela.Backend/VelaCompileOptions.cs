namespace Vela.Backend;

/// <summary>Optional compiler behaviors. The defaults produce an ordinary program with no extra bookkeeping.</summary>
/// <param name="CollectSemanticModel">
/// Records declarations and resolved references for editor tooling in <see cref="VelaCompilation.SemanticModel"/>.
/// </param>
/// <param name="TestMode">
/// Emits a test runner entry point that executes every <c>@test</c> function instead of <c>main</c>.
/// </param>
/// <param name="Coverage">
/// Emits a <c>VelaCoverage.Hit</c> call before every statement so a test run can report statement coverage.
/// </param>
/// <param name="DebugHooks">
/// Emits a <c>VelaDebugger.Statement</c> call before every statement so <c>vela-dap</c> can stop execution.
/// </param>
public sealed record VelaCompileOptions(bool CollectSemanticModel = false, bool TestMode = false, bool Coverage = false, bool DebugHooks = false)
{
    public bool Profile { get; init; }

    /// <summary>
    /// Gets whether the generated code omits the checks that cannot fail and groups the others. The results and the
    /// failures of a program are the same without it, which the tests of the optimizer rely on.
    /// </summary>
    public bool Optimize { get; init; } = true;

    public IReadOnlyList<VelaNuGetReference> NuGet { get; init; } = [];

    /// <summary>Optional cache of parsed files and generated bodies for repeated builds of a package.</summary>
    public VelaSyntaxCache? SyntaxCache { get; init; }

    /// <summary>Gets the options used when none are supplied.</summary>
    public static VelaCompileOptions Default { get; } = new();
}
