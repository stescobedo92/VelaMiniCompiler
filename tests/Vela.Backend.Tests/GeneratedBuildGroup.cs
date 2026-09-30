using Xunit;

namespace Vela.Backend.Tests;

/// <summary>
/// Serializes test classes that build generated projects. Every generated project references the same
/// Vela.Runtime project, so concurrent SDK builds would race on its Release outputs.
/// </summary>
[CollectionDefinition(Name)]
public sealed class GeneratedBuildGroup
{
    public const string Name = "Generated builds";
}
