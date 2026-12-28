namespace Vela.Http.Graphql;

/// <summary>A position in the text of a document. Lines and columns are only computed for errors.</summary>
internal readonly record struct GraphqlLocation(int Offset);

internal enum GraphqlOperationKind : byte { Query, Mutation, Subscription }

internal enum GraphqlValueKind : byte { Null, Int, Float, String, Boolean, Enum, List, Object, Variable }

/// <summary>A parsed executable document: operations and fragments.</summary>
internal sealed class GraphqlDocument(string text)
{
    public string Text { get; } = text;
    public List<GraphqlOperation> Operations { get; } = [];
    public Dictionary<string, GraphqlFragment> Fragments { get; } = new(StringComparer.Ordinal);

    /// <summary>Whether a directive can remove fields, so that the selected fields depend on the variables.</summary>
    public bool HasConditions { get; set; }
}

internal sealed class GraphqlOperation(GraphqlOperationKind kind, string? name, GraphqlLocation location)
{
    public GraphqlOperationKind Kind { get; } = kind;
    public string? Name { get; } = name;
    public GraphqlLocation Location { get; } = location;
    public List<GraphqlVariable> Variables { get; } = [];
    public List<GraphqlDirective> Directives { get; set; } = [];
    public List<GraphqlSelection> Selections { get; set; } = [];

    /// <summary>The merged fields, kept with the document when they do not depend on variables.</summary>
    public GraphqlOperationPlan? Plan { get; set; }
}

internal sealed record GraphqlVariable(string Name, GraphqlTypeName Type, GraphqlVariableValue Default, List<GraphqlDirective> Directives, GraphqlLocation Location);

/// <summary>The value of a variable, or null without one, and the size of what the client sent for it.</summary>
internal readonly record struct GraphqlVariableValue(GraphqlValue? Value, int Size);

/// <summary>A type as written in a variable definition: <c>Name</c>, <c>[Item]</c>, or either with <c>!</c>.</summary>
internal sealed record GraphqlTypeName(string? Name, GraphqlTypeName? Item, bool IsNonNull)
{
    public override string ToString() => (Name ?? $"[{Item}]") + (IsNonNull ? "!" : "");
}

internal sealed class GraphqlFragment(string name, string on, GraphqlLocation location)
{
    public string Name { get; } = name;
    public string On { get; } = on;
    public GraphqlLocation Location { get; } = location;
    public List<GraphqlDirective> Directives { get; set; } = [];
    public List<GraphqlSelection> Selections { get; set; } = [];
}

internal sealed record GraphqlDirective(string Name, List<GraphqlArgument> Arguments, GraphqlLocation Location);

internal sealed record GraphqlArgument(string Name, GraphqlValue Value, GraphqlLocation Location);

internal abstract class GraphqlSelection(GraphqlLocation location)
{
    public GraphqlLocation Location { get; } = location;
    public List<GraphqlDirective> Directives { get; set; } = [];
}

internal sealed class GraphqlFieldNode(string key, string name, GraphqlLocation location) : GraphqlSelection(location)
{
    /// <summary>The alias, or the name without one.</summary>
    public string Key { get; } = key;
    public string Name { get; } = name;
    public List<GraphqlArgument> Arguments { get; init; } = [];

    /// <summary>The size of the arguments in the document.</summary>
    public int ArgumentsSize { get; init; }

    /// <summary>The variables that the arguments read, as many times as they appear.</summary>
    public string[] Variables { get; init; } = [];
    public List<GraphqlSelection>? Selections { get; set; }
}

internal sealed class GraphqlSpread(string name, GraphqlLocation location) : GraphqlSelection(location)
{
    public string Name { get; } = name;
}

internal sealed class GraphqlInlineFragment(string? on, GraphqlLocation location) : GraphqlSelection(location)
{
    public string? On { get; } = on;
    public List<GraphqlSelection> Selections { get; set; } = [];
}

/// <summary>An input value from the document or from the JSON variables.</summary>
public sealed class GraphqlValue
{
    internal static readonly GraphqlValue Null = new(GraphqlValueKind.Null, "null", default);

    internal GraphqlValue(GraphqlValueKind kind, string text, GraphqlLocation location)
    {
        Kind = kind;
        Text = text;
        Location = location;
    }

    internal GraphqlValueKind Kind { get; }

    /// <summary>The text of a scalar, the name of an enum value, or the name of a variable.</summary>
    internal string Text { get; }
    internal GraphqlLocation Location { get; }
    internal List<GraphqlValue> Items { get; init; } = [];
    internal List<GraphqlArgument> Fields { get; init; } = [];
}

/// <summary>A problem of the request, reported before any resolver runs.</summary>
internal sealed class GraphqlRequestException(string message, GraphqlLocation? location = null) : Exception(message)
{
    public GraphqlLocation? Location { get; } = location;
}
