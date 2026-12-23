using System.Runtime.ExceptionServices;
using Vela.Runtime;

namespace Vela.Http.Graphql;

/// <summary>
/// The values of one selected field for all its parents, in the order of the response. Each call to
/// <see cref="Write"/> writes the next value.
/// </summary>
internal abstract class GraphqlColumn
{
    /// <summary>Writes the next value. Returns false if it has an error and its type does not allow null.</summary>
    internal abstract bool Write(GraphqlResponse response);
}

/// <summary>Describes how values of a Vela type become part of a response.</summary>
public abstract class GraphqlOutput<T>
{
    private protected GraphqlOutput(GraphqlType type) => Type = type;

    internal GraphqlType Type { get; }

    /// <summary>Whether the type contains no objects, so its values are written without resolving anything.</summary>
    internal virtual bool IsLeaf => false;

    /// <summary>Writes a value of a leaf type.</summary>
    internal virtual bool Write(GraphqlResponse response, T value) => throw new InvalidOperationException("The type has fields.");

    /// <summary>Resolves the fields selected below the values.</summary>
    internal virtual ValueTask<GraphqlColumn> ExecuteAsync(GraphqlContext context, GraphqlPlanField field, T[] values) =>
        new(new GraphqlLeafColumn<T>(this, values));

    private protected static ValueTask<GraphqlColumn> Wrap<TState>(
        ValueTask<GraphqlColumn> pending, TState state, Func<TState, GraphqlColumn, GraphqlColumn> wrap)
    {
        return pending.IsCompletedSuccessfully ? new(wrap(state, pending.Result)) : WaitAsync(pending, state, wrap);

        static async ValueTask<GraphqlColumn> WaitAsync(
            ValueTask<GraphqlColumn> pending, TState state, Func<TState, GraphqlColumn, GraphqlColumn> wrap) => wrap(state, await pending);
    }
}

internal sealed class GraphqlLeafColumn<T>(GraphqlOutput<T> type, T[] values) : GraphqlColumn
{
    private int _next;

    internal override bool Write(GraphqlResponse response) => type.Write(response, values[_next++]);
}

/// <summary>A type without fields.</summary>
public sealed class GraphqlScalar<T> : GraphqlOutput<T>
{
    private readonly Func<GraphqlResponse, T, bool> _write;

    internal GraphqlScalar(GraphqlType type, Func<GraphqlResponse, T, bool> write) : base(type) => _write = write;

    internal override bool IsLeaf => true;
    internal override bool Write(GraphqlResponse response, T value) => _write(response, value);
}

#pragma warning disable CA1711 // The name follows the kinds of the GraphQL specification.
/// <summary>An enum whose variants carry no data.</summary>
public sealed class GraphqlEnum<T> : GraphqlOutput<T>
{
    private readonly Func<T, int> _index;
    private readonly byte[][] _names;

    /// <summary>Describes an enum. <paramref name="index"/> returns the position of a value in <paramref name="values"/>.</summary>
    public GraphqlEnum(string name, string? description, GraphqlEnumValue[] values, Func<T, int> index)
        : base(new GraphqlType(GraphqlKind.Enum, name, description) { Values = values }.NonNull)
    {
        _index = index;
        _names = Array.ConvertAll(values, static value => System.Text.Encoding.UTF8.GetBytes($"\"{value.Name}\""));
    }

    internal override bool IsLeaf => true;

    internal override bool Write(GraphqlResponse response, T value)
    {
        response.Raw(_names[_index(value)]);
        return true;
    }
}

#pragma warning restore CA1711

/// <summary>A value that can be absent, which clients see as a nullable type.</summary>
public sealed class GraphqlOption<T>(GraphqlOutput<T> item) : GraphqlOutput<Option<T>>(item.Type.Nullable)
{
    internal override bool IsLeaf => item.IsLeaf;

    internal override bool Write(GraphqlResponse response, Option<T> value)
    {
        var start = response.Length;
        if (value.TryGetValue(out var present) && item.Write(response, present))
        {
            return true;
        }

        response.Truncate(start);
        response.Raw("null"u8);
        return true;
    }

    internal override ValueTask<GraphqlColumn> ExecuteAsync(GraphqlContext context, GraphqlPlanField field, Option<T>[] values)
    {
        if (IsLeaf)
        {
            return base.ExecuteAsync(context, field, values);
        }

        var count = 0;
        foreach (var value in values)
        {
            count += value.HasValue ? 1 : 0;
        }

        var present = new T[count];
        count = 0;
        foreach (var value in values)
        {
            if (value.TryGetValue(out var item))
            {
                present[count++] = item;
            }
        }

        return Wrap(count == 0 ? new(GraphqlEmptyColumn.Instance) : item.ExecuteAsync(context, field, present), values,
            static (values, items) => new Column(values, items));
    }

    private sealed class Column(Option<T>[] values, GraphqlColumn items) : GraphqlColumn
    {
        private int _next;

        internal override bool Write(GraphqlResponse response)
        {
            var start = response.Length;
            if (!values[_next++].HasValue || !items.Write(response))
            {
                response.Truncate(start);
                response.Raw("null"u8);
            }

            return true;
        }
    }
}

/// <summary>The column of a level without values, so nothing below it is resolved.</summary>
internal sealed class GraphqlEmptyColumn : GraphqlColumn
{
    internal static readonly GraphqlEmptyColumn Instance = new();

    internal override bool Write(GraphqlResponse response) => throw new InvalidOperationException("The column has no values.");
}

/// <summary>A list of values.</summary>
public sealed class GraphqlList<T>(GraphqlOutput<T> item) : GraphqlOutput<VelaVector<T>>(item.Type.List.NonNull)
{
    internal override bool IsLeaf => item.IsLeaf;

    internal override bool Write(GraphqlResponse response, VelaVector<T> value)
    {
        response.Context?.CountItems(value.Count);
        var isValid = true;
        var level = response.Enter();
        response.Byte((byte)'[');
        var index = 0;
        foreach (var element in value)
        {
            if (index != 0)
            {
                response.Byte((byte)',');
            }

            response.SetPath(level, index++);
            isValid &= item.Write(response, element);
        }

        response.Byte((byte)']');
        response.Leave();
        return isValid;
    }

    internal override ValueTask<GraphqlColumn> ExecuteAsync(GraphqlContext context, GraphqlPlanField field, VelaVector<T>[] values)
    {
        if (IsLeaf)
        {
            return base.ExecuteAsync(context, field, values);
        }

        // The items of every list form one level, so a batch resolver below receives all of them at once.
        var counts = new int[values.Length];
        var total = 0;
        for (var index = 0; index < values.Length; index++)
        {
            counts[index] = values[index].Count;
            total = checked(total + counts[index]);
        }

        context.CountItems(total);
        var items = new T[total];
        total = 0;
        foreach (var list in values)
        {
            foreach (var element in list)
            {
                items[total++] = element;
            }
        }

        return Wrap(total == 0 ? new(GraphqlEmptyColumn.Instance) : item.ExecuteAsync(context, field, items), counts,
            static (counts, items) => new Column(counts, items));
    }

    private sealed class Column(int[] counts, GraphqlColumn items) : GraphqlColumn
    {
        private int _next;

        internal override bool Write(GraphqlResponse response)
        {
            // Every item is written even after an invalid one, because the columns below advance with them.
            var isValid = true;
            var level = response.Enter();
            response.Byte((byte)'[');
            var count = counts[_next++];
            for (var index = 0; index < count; index++)
            {
                if (index != 0)
                {
                    response.Byte((byte)',');
                }

                response.SetPath(level, index);
                isValid &= items.Write(response);
            }

            response.Byte((byte)']');
            response.Leave();
            return isValid;
        }
    }
}

/// <summary>A type with fields.</summary>
public sealed class GraphqlObject<T> : GraphqlOutput<T>
{
    /// <summary>Describes a type. <paramref name="fields"/> runs after all descriptors exist, so types can refer to each other.</summary>
    public GraphqlObject(string name, string? description, Func<GraphqlField<T>[]> fields)
        : base(new GraphqlType(GraphqlKind.Object, name, description) { Fields = new(() => fields()) }.NonNull)
    {
    }

    internal override ValueTask<GraphqlColumn> ExecuteAsync(GraphqlContext context, GraphqlPlanField field, T[] values) =>
        ExecuteAsync(context, field.Plan!, values, isSerial: false);

    internal static ValueTask<GraphqlColumn> ExecuteAsync(GraphqlContext context, GraphqlPlan plan, T[] values, bool isSerial)
    {
        context.Cancellation.ThrowIfCancellationRequested();
        var columns = new GraphqlColumn[plan.Fields.Length];
        ValueTask<GraphqlColumn>[]? pending = null;
        for (var index = 0; index < columns.Length; index++)
        {
            var field = plan.Fields[index];
            if (field.Field is null)
            {
                columns[index] = field.TypeName!;
                continue;
            }

            ValueTask<GraphqlColumn> column;
            try
            {
                column = ((GraphqlField<T>)field.Field).ExecuteAsync(context, field, values);
            }
            catch (Exception exception) when (pending is not null)
            {
                column = ValueTask.FromException<GraphqlColumn>(exception);
            }

            if (column.IsCompletedSuccessfully)
            {
                columns[index] = column.Result;
                continue;
            }

            if (isSerial)
            {
                // The next mutation starts after this one and everything below it has finished.
                return ContinueAsync(context, plan, values, columns, index, column);
            }

            (pending ??= new ValueTask<GraphqlColumn>[columns.Length])[index] = column;
        }

        return pending is null ? new(new Column(plan, columns)) : WaitAsync(plan, columns, pending);
    }

    private static async ValueTask<GraphqlColumn> WaitAsync(GraphqlPlan plan, GraphqlColumn[] columns, ValueTask<GraphqlColumn>[] pending)
    {
        ExceptionDispatchInfo? failure = null;
        for (var index = 0; index < columns.Length; index++)
        {
            try
            {
                columns[index] ??= await pending[index];
            }
            catch (Exception exception)
            {
                // The other handlers still use the request, so the response has to wait for them.
                failure ??= ExceptionDispatchInfo.Capture(exception);
            }
        }

        failure?.Throw();
        return new Column(plan, columns);
    }

    private static async ValueTask<GraphqlColumn> ContinueAsync(
        GraphqlContext context, GraphqlPlan plan, T[] values, GraphqlColumn[] columns, int index, ValueTask<GraphqlColumn> current)
    {
        columns[index] = await current;
        while (++index < columns.Length)
        {
            var field = plan.Fields[index];
            columns[index] = field.Field is null ? field.TypeName! : await ((GraphqlField<T>)field.Field).ExecuteAsync(context, field, values);
        }

        return new Column(plan, columns);
    }

    private sealed class Column(GraphqlPlan plan, GraphqlColumn[] columns) : GraphqlColumn
    {
        internal override bool Write(GraphqlResponse response)
        {
            var isValid = true;
            var level = response.Enter();
            response.Byte((byte)'{');
            for (var index = 0; index < columns.Length; index++)
            {
                if (index != 0)
                {
                    response.Byte((byte)',');
                }

                var field = plan.Fields[index];
                response.SetPath(level, field);
                response.Raw(field.Key);
                isValid &= columns[index].Write(response);
            }

            response.Byte((byte)'}');
            response.Leave();
            return isValid;
        }
    }
}

/// <summary>One of the object types of a union, and how to take its value out of <typeparamref name="T"/>.</summary>
public abstract class GraphqlVariant<T>
{
    private protected GraphqlVariant(GraphqlType type) => Type = type;

    internal GraphqlType Type { get; }
    internal abstract ValueTask<GraphqlColumn> ExecuteAsync(GraphqlContext context, GraphqlPlan plan, T[] values, int[] indexes, int index, int count);
}

/// <inheritdoc />
public sealed class GraphqlVariant<T, TMember>(GraphqlObject<TMember> type, Func<T, TMember> get) : GraphqlVariant<T>(type.Type.Nullable)
{
    internal override ValueTask<GraphqlColumn> ExecuteAsync(
        GraphqlContext context, GraphqlPlan plan, T[] values, int[] indexes, int index, int count)
    {
        var members = new TMember[count];
        count = 0;
        for (var position = 0; position < values.Length; position++)
        {
            if (indexes[position] == index)
            {
                members[count++] = get(values[position]);
            }
        }

        return GraphqlObject<TMember>.ExecuteAsync(context, plan, members, isSerial: false);
    }
}

/// <summary>An enum whose variants each carry a record.</summary>
public sealed class GraphqlUnion<T> : GraphqlOutput<T>
{
    private readonly Lazy<GraphqlVariant<T>[]> _variants;
    private readonly Func<T, int> _index;

    /// <summary>Describes a union. <paramref name="index"/> returns the position of the variant of a value.</summary>
    public GraphqlUnion(string name, string? description, Func<GraphqlVariant<T>[]> variants, Func<T, int> index)
        : this(name, description, new Lazy<GraphqlVariant<T>[]>(variants), index)
    {
    }

    private GraphqlUnion(string name, string? description, Lazy<GraphqlVariant<T>[]> variants, Func<T, int> index)
        : base(new GraphqlType(GraphqlKind.Union, name, description)
        {
            Members = new(() => Array.ConvertAll(variants.Value, static variant => variant.Type))
        }.NonNull)
    {
        _variants = variants;
        _index = index;
    }

    internal override async ValueTask<GraphqlColumn> ExecuteAsync(GraphqlContext context, GraphqlPlanField field, T[] values)
    {
        var variants = _variants.Value;
        var indexes = new int[values.Length];
        var counts = new int[variants.Length];
        for (var position = 0; position < values.Length; position++)
        {
            counts[indexes[position] = _index(values[position])]++;
        }

        var columns = new GraphqlColumn[variants.Length];
        for (var index = 0; index < variants.Length; index++)
        {
            if (counts[index] != 0)
            {
                columns[index] = await variants[index].ExecuteAsync(context, field.Variants![index], values, indexes, index, counts[index]);
            }
        }

        return new Column(indexes, columns);
    }

    private sealed class Column(int[] indexes, GraphqlColumn[] columns) : GraphqlColumn
    {
        private int _next;

        internal override bool Write(GraphqlResponse response) => columns[indexes[_next++]].Write(response);
    }
}
