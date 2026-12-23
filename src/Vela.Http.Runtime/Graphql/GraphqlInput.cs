using System.Diagnostics.CodeAnalysis;
using Vela.Runtime;

namespace Vela.Http.Graphql;

/// <summary>An argument that a handler cannot receive. The client sees its message.</summary>
internal sealed class GraphqlInputException(string message) : Exception(message);

/// <summary>Describes how an argument becomes a Vela value.</summary>
public abstract class GraphqlInput<T>
{
    private protected GraphqlInput(GraphqlType type) => Type = type;

    /// <summary>The type that clients see.</summary>
    public GraphqlType Type { get; }

    /// <summary>Reads a value that was checked against <see cref="Type"/>.</summary>
    internal abstract T Read(GraphqlValue value, GraphqlContext context);

    /// <summary>Gets the value of an argument that the client left out.</summary>
    internal virtual T ReadMissing(string name) => throw new GraphqlInputException($"'{name}' is required.");
}

/// <summary>A type without fields.</summary>
public sealed class GraphqlScalarInput<T> : GraphqlInput<T>
{
    private readonly Func<GraphqlValue, (bool, T)> _read;

    internal GraphqlScalarInput(GraphqlType type, Func<GraphqlValue, (bool, T)> read) : base(type) => _read = read;

    internal override T Read(GraphqlValue value, GraphqlContext context) => _read(value) is (true, var result)
        ? result
        : throw new GraphqlInputException($"Expected a value of type {Type}.");
}

/// <summary>An enum whose variants carry no data.</summary>
public sealed class GraphqlEnumInput<T>(GraphqlEnum<T> type, Func<int, T> value) : GraphqlInput<T>(type.Type)
{
    internal override T Read(GraphqlValue source, GraphqlContext context)
    {
        var values = Type.Named.Values;
        for (var index = 0; index < values.Count; index++)
        {
            if (values[index].Name == source.Text)
            {
                return value(index);
            }
        }

        throw new GraphqlInputException($"Expected a value of type {Type}.");
    }
}

/// <summary>A value that clients can leave out or set to null.</summary>
public sealed class GraphqlOptionInput<T>(GraphqlInput<T> item) : GraphqlInput<Option<T>>(item.Type.Nullable)
{
    internal override Option<T> Read(GraphqlValue value, GraphqlContext context) =>
        value.Kind == GraphqlValueKind.Null ? Option.None<T>() : Option.Some(item.Read(value, context));

    internal override Option<T> ReadMissing(string name) => Option.None<T>();
}

/// <summary>A list. A single value is accepted as a list of one item.</summary>
public sealed class GraphqlListInput<T>(GraphqlInput<T> item) : GraphqlInput<VelaVector<T>>(item.Type.List.NonNull)
{
    internal override VelaVector<T> Read(GraphqlValue value, GraphqlContext context)
    {
        if (value.Kind != GraphqlValueKind.List)
        {
            var single = new VelaVector<T>(1);
            single.Append(item.Read(value, context));
            return single;
        }

        var items = new VelaVector<T>(value.Items.Count);
        foreach (var element in value.Items)
        {
            items.Append(item.Read(context.Resolve(element) ?? GraphqlValue.Null, context));
        }

        return items;
    }
}

/// <summary>A record that clients send.</summary>
public sealed class GraphqlInputObject<T> : GraphqlInput<T>
{
    private readonly Func<GraphqlReader, T> _create;

    /// <summary>Describes a record. <paramref name="fields"/> runs after all descriptors exist, so types can refer to each other.</summary>
    public GraphqlInputObject(string name, string? description, Func<GraphqlInputField[]> fields, Func<GraphqlReader, T> create)
        : base(new GraphqlType(GraphqlKind.InputObject, name, description) { Inputs = new(fields) }.NonNull) => _create = create;

    internal override T Read(GraphqlValue value, GraphqlContext context) => value.Kind == GraphqlValueKind.Object
        ? _create(new GraphqlReader(value.Fields, Type.Named.Inputs!.Value, context))
        : throw new GraphqlInputException($"Expected a value of type {Type}.");
}

/// <summary>Reads the fields of a record that a client sent.</summary>
public readonly struct GraphqlReader
{
    private readonly List<GraphqlArgument> _values;
    private readonly GraphqlInputField[] _fields;
    private readonly GraphqlContext _context;

    internal GraphqlReader(List<GraphqlArgument> values, GraphqlInputField[] fields, GraphqlContext context)
    {
        _values = values;
        _fields = fields;
        _context = context;
    }

    /// <summary>Reads the field at a position of the record.</summary>
    public T Read<T>(int index, GraphqlInput<T> type)
    {
        ArgumentNullException.ThrowIfNull(type);
        var field = _fields[index];
        GraphqlValue? value = null;
        foreach (var argument in _values)
        {
            if (argument.Name == field.Name)
            {
                value = _context.Resolve(argument.Value);
                break;
            }
        }

        // A variable without a value counts as an argument that was left out. A null one can reach a field that does
        // not accept it only when the variable has a default value.
        if (value is null || (value.Kind == GraphqlValueKind.Null && field.IsMandatory))
        {
            return type.ReadMissing(field.Name);
        }

        var result = type.Read(value, _context);
        if (result is string text)
        {
            if (field.IsRequiredText && string.IsNullOrWhiteSpace(text))
            {
                throw new GraphqlInputException($"'{field.Name}' cannot be blank.");
            }

            if (text.Length > field.MaximumLength)
            {
                throw new GraphqlInputException($"'{field.Name}' accepts at most {field.MaximumLength} characters.");
            }
        }

        return result;
    }
}

/// <summary>Checks a literal or a JSON variable against the type of an argument.</summary>
internal static class GraphqlInputChecker
{
    /// <param name="type">The expected type.</param>
    /// <param name="value">The value to check.</param>
    /// <param name="isJson">Whether the value comes from JSON, where the values of an enum are strings.</param>
    /// <param name="report">Receives every problem.</param>
    /// <param name="onVariable">Receives every variable inside the value and the type of its position.</param>
    public static void Check(GraphqlType type, GraphqlValue value, bool isJson,
        Action<string, GraphqlValue> report, Action<GraphqlValue, GraphqlType>? onVariable = null)
    {
        if (value.Kind == GraphqlValueKind.Variable)
        {
            onVariable?.Invoke(value, type);
            return;
        }

        if (type.Kind == GraphqlKind.NonNull)
        {
            if (value.Kind == GraphqlValueKind.Null)
            {
                report($"Expected a value of type {type}, but found null.", value);
                return;
            }

            type = type.Item!;
        }

        if (value.Kind == GraphqlValueKind.Null)
        {
            return;
        }

        switch (type.Kind)
        {
            case GraphqlKind.List when value.Kind == GraphqlValueKind.List:
                foreach (var item in value.Items)
                {
                    Check(type.Item!, item, isJson, report, onVariable);
                }

                break;
            case GraphqlKind.List:
                Check(type.Item!, value, isJson, report, onVariable);
                break;
            case GraphqlKind.InputObject when value.Kind == GraphqlValueKind.Object:
                CheckFields(type.Inputs!.Value, value.Fields, $"The type {type}", value, isJson, report, onVariable);
                break;
            case GraphqlKind.Enum when value.Kind == GraphqlValueKind.Enum || (isJson && value.Kind == GraphqlValueKind.String):
                if (!type.Values.Any(member => member.Name == value.Text))
                {
                    report($"The type {type} has no value '{Shorten(value.Text)}'.", value);
                }

                break;
            case GraphqlKind.Scalar when type.Accepts!(value):
                break;
            default:
                report($"Expected a value of type {type}.", value);
                break;
        }
    }

    public static void CheckFields(GraphqlInputField[] fields, List<GraphqlArgument> values, string owner, GraphqlValue parent, bool isJson,
        Action<string, GraphqlValue> report, Action<GraphqlValue, GraphqlType>? onVariable)
    {
        for (var index = 0; index < values.Count; index++)
        {
            var value = values[index];
            for (var previous = 0; previous < index; previous++)
            {
                if (values[previous].Name == value.Name)
                {
                    report($"'{Shorten(value.Name)}' appears more than once.", value.Value);
                    break;
                }
            }

            if (Array.Find(fields, field => field.Name == value.Name) is { } field)
            {
                Check(field.Type, value.Value, isJson, report, onVariable);
            }
            else
            {
                report($"{owner} has no argument or field '{Shorten(value.Name)}'.", value.Value);
            }
        }

        foreach (var field in fields)
        {
            if (field.IsMandatory && !values.Exists(value => value.Name == field.Name))
            {
                report($"{owner} requires '{field.Name}' of type {field.Type}.", parent);
            }
        }
    }

    [return: NotNullIfNotNull(nameof(text))]
    public static string? Shorten(string? text) => text is { Length: > 80 } ? text[..80] + "..." : text;
}
