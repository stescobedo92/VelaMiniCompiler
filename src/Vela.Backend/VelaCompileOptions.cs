namespace Vela.Backend;

/// <summary>Optional compiler behaviors. The defaults produce an ordinary program with no extra bookkeeping.</summary>
/// <param name="CollectSemanticModel">
/// Records declarations and resolved references for editor tooling in <see cref="VelaCompilation.SemanticModel"/>.
/// </param>
/// <param name="TestMode">
/// Emits a test runner entry point that executes every <c>@test</c> function instead of <c>main</c>.
/// </param>
public sealed record VelaCompileOptions(bool CollectSemanticModel = false, bool TestMode = false)
{
    /// <summary>Gets the options used when none are supplied.</summary>
    public static VelaCompileOptions Default { get; } = new();
}
