using System.Globalization;
using Vela.Backend.Semantics;
using Vela.Core.Syntax;

namespace Vela.Backend;

/// <summary>The generated code of a function, a method or the script, and what the rest of the program has to know about it.</summary>
/// <param name="name">The name of the body in the call graph.</param>
/// <param name="start">Where its code starts.</param>
internal sealed class WrittenBody(string name, int start)
{
    public string Name => name;

    public int Start => start;

    public int End { get; set; }

    /// <summary>
    /// Gets or sets where the declaration starts, where its name ends and where its body ends, counted from the start of the
    /// code. It is null for a function that no loop can expand.
    /// </summary>
    public (int Start, int Name, int End)? Declaration { get; set; }

    /// <summary>Gets or sets the function that a loop can expand, or null if its code comes from the cache.</summary>
    public FunctionDeclarationSyntax? Function { get; set; }

    /// <summary>Gets the bodies that this code can run, with the function or the lambda that runs each one.</summary>
    public HashSet<(string Caller, string Target, bool IsInLoop)> Calls { get; } = [];

    /// <summary>Gets the calls in loops that could be expanded.</summary>
    public Dictionary<(string Target, int Depth), Expansion> Expansions { get; } = [];

    /// <summary>Gets the bodies whose copies this code calls.</summary>
    public HashSet<string> Expanded { get; } = new(StringComparer.Ordinal);

    public bool HasLoops { get; set; }

    /// <summary>Gets or sets whether the calls to copies are kept.</summary>
    public bool Expands { get; set; } = true;

    /// <summary>Gets the function and its lambdas.</summary>
    public IEnumerable<string> Callers => Calls.Select(static call => call.Caller).Where(static caller => caller != CallGraph.AnyValue);

    /// <summary>Returns a text from which <see cref="Read"/> gets everything that does not depend on the place of the code.</summary>
    public string Summary()
    {
        var place = Declaration is { } declaration
            ? string.Create(CultureInfo.InvariantCulture, $"{declaration.Start} {declaration.Name} {declaration.End}")
            : string.Empty;
        return string.Join('\n', [place, string.Join('\t', Expanded), HasLoops ? "loops" : string.Empty,
            .. Calls.Select(static call => $"{(call.IsInLoop ? '*' : ' ')}{call.Caller}\t{call.Target}")]);
    }

    public void Read(string summary)
    {
        var lines = summary.Split('\n');
        if (lines[0].Split(' ') is [var declaration, var end, var body])
        {
            Declaration = (Parse(declaration), Parse(end), Parse(body));
        }

        Expanded.UnionWith(lines[1].Split('\t', StringSplitOptions.RemoveEmptyEntries));
        HasLoops = lines[2].Length > 0;
        foreach (var line in lines.AsSpan(3))
        {
            var separator = line.IndexOf('\t', StringComparison.Ordinal);
            _ = Calls.Add((line[1..separator], line[(separator + 1)..], line[0] == '*'));
        }
    }

    private static int Parse(string number) => int.Parse(number, CultureInfo.InvariantCulture);

    /// <summary>The calls to one function in the loops of one depth.</summary>
    internal sealed record Expansion(int Index, int Size)
    {
        public HashSet<CallExpressionSyntax> Sites { get; } = new(ReferenceEqualityComparer.Instance);
    }
}
