namespace Vela.Http.Graphql;

internal enum GraphqlKind : byte { Scalar, Object, Union, Enum, InputObject, List, NonNull }

/// <summary>A type of a schema as clients see it. It does not depend on the Vela type that produces its values.</summary>
public sealed class GraphqlType
{
    private GraphqlType? _nonNull;
    private GraphqlType? _list;

    internal GraphqlType(GraphqlKind kind, string? name, string? description = null, GraphqlType? item = null)
    {
        Kind = kind;
        Name = name;
        Description = description;
        Item = item;
    }

    internal GraphqlKind Kind { get; }
    internal string? Name { get; }
    internal string? Description { get; }

    /// <summary>The type inside a list or non-null type.</summary>
    internal GraphqlType? Item { get; }

    internal string? SpecifiedBy { get; init; }

    /// <summary>For a scalar, returns whether it accepts a value.</summary>
    internal Func<GraphqlValue, bool>? Accepts { get; init; }
    internal IReadOnlyList<GraphqlEnumValue> Values { get; init; } = [];

    // Types can refer to each other, so their parts are read after every descriptor exists.
    internal Lazy<GraphqlField[]>? Fields { get; init; }
    internal Lazy<GraphqlInputField[]>? Inputs { get; init; }
    internal Lazy<GraphqlType[]>? Members { get; init; }

    internal GraphqlType NonNull => Kind == GraphqlKind.NonNull ? this : _nonNull ??= new GraphqlType(GraphqlKind.NonNull, null, item: this);
    internal GraphqlType Nullable => Kind == GraphqlKind.NonNull ? Item! : this;
    internal GraphqlType List => _list ??= new GraphqlType(GraphqlKind.List, null, item: this);
    internal GraphqlType Named => Item is null ? this : Item.Named;
    internal bool IsComposite => Kind is GraphqlKind.Object or GraphqlKind.Union;
    internal bool IsInput => Kind is GraphqlKind.Scalar or GraphqlKind.Enum or GraphqlKind.InputObject;

    /// <summary>Returns the type as written in a document, such as <c>[Order!]!</c>.</summary>
    public override string ToString() => Kind switch
    {
        GraphqlKind.NonNull => Item + "!",
        GraphqlKind.List => $"[{Item}]",
        _ => Name!
    };
}

/// <summary>A value of an enum type.</summary>
public sealed record GraphqlEnumValue(string Name, string? Description = null, string? Deprecation = null);

/// <summary>An argument, or a field of an input type.</summary>
/// <param name="Name">The name clients use.</param>
/// <param name="Type">The accepted type.</param>
/// <param name="Description">The documentation of the field.</param>
/// <param name="Deprecation">Why clients should not use it, or null.</param>
/// <param name="IsRequiredText">Whether blank text is rejected.</param>
/// <param name="MaximumLength">The longest accepted text.</param>
public sealed record GraphqlInputField(string Name, GraphqlType Type, string? Description = null, string? Deprecation = null,
    bool IsRequiredText = false, int MaximumLength = int.MaxValue)
{
    internal bool IsMandatory => Type.Kind == GraphqlKind.NonNull;
}

/// <summary>A field of an object type.</summary>
public abstract class GraphqlField
{
    private protected GraphqlField(string name, GraphqlType type, string? description, string? deprecation)
    {
        Name = name;
        Type = type;
        Description = description;
        Deprecation = deprecation;
    }

    internal string Name { get; }
    internal GraphqlType Type { get; }
    internal string? Description { get; }
    internal string? Deprecation { get; }
    internal virtual GraphqlInputField[] Arguments => [];

    /// <summary>Whether the field accepts every argument, as the fields that return JSON text do.</summary>
    internal virtual bool AcceptsAnyArgument => false;
}

/// <summary>A field of the objects of type <typeparamref name="TParent"/>.</summary>
public abstract class GraphqlField<TParent> : GraphqlField
{
    private protected GraphqlField(string name, GraphqlType type, string? description, string? deprecation)
        : base(name, type, description, deprecation)
    {
    }

    /// <summary>Resolves the field once for every parent at this level of the query.</summary>
    internal abstract ValueTask<GraphqlColumn> ExecuteAsync(GraphqlContext context, GraphqlPlanField field, TParent[] parents);
}
