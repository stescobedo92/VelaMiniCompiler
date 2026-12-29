using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>The generated code of a function, a method or the script, and the calls that it has.</summary>
/// <param name="name">The name of the body in the call graph.</param>
/// <param name="function">The function or method, or null for the code of something else.</param>
/// <param name="start">Where its code starts.</param>
internal sealed class WrittenBody(string name, FunctionDeclarationSyntax? function, int start)
{
    public string Name => name;

    public FunctionDeclarationSyntax? Function => function;

    public int Start => start;

    public int End { get; set; }

    /// <summary>
    /// Gets or sets where the declaration starts, where its name ends and where its body ends, counted from the start of the
    /// code. It is null for what is not a function, and for a function that has several versions.
    /// </summary>
    public (int Start, int Name, int End)? Declaration { get; set; }

    /// <summary>Gets the bodies that this code can run, with the function or the lambda that runs each one.</summary>
    public HashSet<(string Caller, string Target, bool IsInLoop)> Calls { get; } = [];

    /// <summary>Gets the calls that can use a copy. Their order is the number that the code has in the place of the choice.</summary>
    public Dictionary<CallExpressionSyntax, (int Index, string Target)> Sites { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>Gets the calls that .NET always expands.</summary>
    public Dictionary<CallExpressionSyntax, string> AlwaysExpanded { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>Gets what the calls do that are not to a function of the program, when their loop would be slower with expansions.</summary>
    public Dictionary<CallExpressionSyntax, LoopWork> Operations { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>Gets or sets what the rest of the program has to know about this code.</summary>
    public BodySummary Summary { get; set; } = BodySummary.Empty;
}
