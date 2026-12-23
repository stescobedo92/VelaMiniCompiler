using Vela.Runtime;

namespace Vela.Http.Graphql;

/// <summary>The parent of the fields of a query, mutation, or subscription.</summary>
public readonly struct GraphqlRoot;

/// <summary>The arguments of a field that takes none.</summary>
public readonly struct GraphqlNoArguments;

/// <summary>Calls a handler written in Vela. An error result is shown to the client.</summary>
public delegate ValueTask<Result<T, string>> GraphqlResolve<in THandler, in TParent, in TArguments, T>(
    THandler handler, TParent parent, TArguments arguments, GraphqlContext context);

/// <summary>A field of a record.</summary>
public sealed class GraphqlProperty<TParent, T>(
    string name, GraphqlOutput<T> type, Func<TParent, T> get, string? description = null, string? deprecation = null)
    : GraphqlField<TParent>(name, type.Type, description, deprecation)
{
    internal override ValueTask<GraphqlColumn> ExecuteAsync(GraphqlContext context, GraphqlPlanField field, TParent[] parents)
    {
        if (type.IsLeaf)
        {
            return new(new Column(type, get, parents));
        }

        var values = new T[parents.Length];
        for (var index = 0; index < parents.Length; index++)
        {
            values[index] = get(parents[index]);
        }

        return type.ExecuteAsync(context, field, values);
    }

    // Reads each value when it is written, without an intermediate array.
    private sealed class Column(GraphqlOutput<T> type, Func<TParent, T> get, TParent[] parents) : GraphqlColumn
    {
        private int _next;

        internal override bool Write(GraphqlResponse response) => type.Write(response, get(parents[_next++]));
    }
}

/// <summary>A field computed by a handler.</summary>
public abstract class GraphqlResolvedField<TParent, TArguments, T> : GraphqlField<TParent>
{
    internal const string InternalError = "The field could not be resolved.";

    private readonly GraphqlOutput<T> _type;
    private readonly GraphqlInput<TArguments>? _arguments;

    private protected GraphqlResolvedField(string name, GraphqlOutput<T> type, GraphqlInput<TArguments>? arguments, string? description)
        : base(name, type.Type, description, null)
    {
        _type = type;
        _arguments = arguments;
    }

    internal override GraphqlInputField[] Arguments => _arguments?.Type.Named.Inputs!.Value ?? [];

    internal override ValueTask<GraphqlColumn> ExecuteAsync(GraphqlContext context, GraphqlPlanField field, TParent[] parents)
    {
        TArguments arguments = default!;
        if (_arguments is not null)
        {
            try
            {
                arguments = _arguments.Read(new GraphqlValue(GraphqlValueKind.Object, "", field.Location) { Fields = field.Arguments }, context);
            }
            catch (GraphqlInputException exception)
            {
                var errors = new string[parents.Length];
                Array.Fill(errors, exception.Message);
                return CompleteAsync(context, field, new T[parents.Length], errors);
            }
        }

        return ResolveAsync(context, field, parents, arguments);
    }

    private protected abstract ValueTask<GraphqlColumn> ResolveAsync(
        GraphqlContext context, GraphqlPlanField field, TParent[] parents, TArguments arguments);

    /// <summary>Hides the exception from the client, since its message can contain paths, SQL, or other internals.</summary>
    private protected string Hide(GraphqlContext context, Exception exception)
    {
        context.Cancellation.ThrowIfCancellationRequested();
        context.Report(Name, exception);
        return InternalError;
    }

    /// <summary>Resolves the fields below the values without an error.</summary>
    private protected ValueTask<GraphqlColumn> CompleteAsync(GraphqlContext context, GraphqlPlanField field, T[] values, string?[]? errors)
    {
        if (errors is null)
        {
            return _type.ExecuteAsync(context, field, values);
        }

        var count = 0;
        var valid = new T[errors.AsSpan().Count((string?)null)];
        for (var index = 0; index < values.Length; index++)
        {
            if (errors[index] is null)
            {
                valid[count++] = values[index];
            }
        }

        return WaitAsync(count == 0 ? new(GraphqlEmptyColumn.Instance) : _type.ExecuteAsync(context, field, valid),
            errors, Type.Kind != GraphqlKind.NonNull);

        static async ValueTask<GraphqlColumn> WaitAsync(ValueTask<GraphqlColumn> values, string?[] errors, bool isNullable) =>
            new Column(await values, errors, isNullable);
    }

    private sealed class Column(GraphqlColumn values, string?[] errors, bool isNullable) : GraphqlColumn
    {
        private int _next;

        internal override bool Write(GraphqlResponse response)
        {
            if (errors[_next++] is not { } error)
            {
                return values.Write(response);
            }

            response.AddError(error);
            response.Raw("null"u8);
            return isNullable;
        }
    }
}

/// <summary>A field whose handler runs once for each parent.</summary>
public sealed class GraphqlResolver<TParent, THandler, TArguments, T>(
    string name, GraphqlOutput<T> type, GraphqlInput<TArguments>? arguments, THandler handler,
    GraphqlResolve<THandler, TParent, TArguments, T> resolve, string? description = null)
    : GraphqlResolvedField<TParent, TArguments, T>(name, type, arguments, description)
{
    // Handlers that wait run at the same time up to this number.
    private const int MaximumConcurrency = 64;

    private protected override ValueTask<GraphqlColumn> ResolveAsync(
        GraphqlContext context, GraphqlPlanField field, TParent[] parents, TArguments arguments)
    {
        var values = new T[parents.Length];
        string?[]? errors = null;
        for (var index = 0; index < parents.Length; index++)
        {
            try
            {
                var call = resolve(handler, parents[index], arguments, context);
                if (!call.IsCompletedSuccessfully)
                {
                    return WaitAsync(context, field, parents, arguments, values, errors, index, call.AsTask());
                }

                Store(call.Result, index, values, ref errors);
            }
            catch (Exception exception)
            {
                (errors ??= new string?[values.Length])[index] = Hide(context, exception);
            }
        }

        return CompleteAsync(context, field, values, errors);
    }

    private async ValueTask<GraphqlColumn> WaitAsync(GraphqlContext context, GraphqlPlanField field, TParent[] parents,
        TArguments arguments, T[] values, string?[]? errors, int first, Task<Result<T, string>> started)
    {
        var running = new Task<Result<T, string>>[Math.Min(MaximumConcurrency, parents.Length - first)];
        running[first % running.Length] = started;
        var next = first + 1;
        for (var index = first; index < parents.Length; index++)
        {
            for (; next < parents.Length && next - index < running.Length; next++)
            {
                running[next % running.Length] = Start(parents[next]);
            }

            try
            {
                Store(await running[index % running.Length], index, values, ref errors);
            }
            catch (Exception exception)
            {
                if (context.Cancellation.IsCancellationRequested)
                {
                    // The other handlers still use the request, so it cannot end before them.
                    await ((Task)Task.WhenAll(running.Where(static task => task is not null))).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                }

                (errors ??= new string?[values.Length])[index] = Hide(context, exception);
            }
        }

        return await CompleteAsync(context, field, values, errors);

        Task<Result<T, string>> Start(TParent parent)
        {
            try
            {
                return resolve(handler, parent, arguments, context).AsTask();
            }
            catch (Exception exception)
            {
                return Task.FromException<Result<T, string>>(exception);
            }
        }
    }

    private static void Store(Result<T, string> result, int index, T[] values, ref string?[]? errors)
    {
        if (result.TryGetValue(out var value))
        {
            values[index] = value;
        }
        else
        {
            (errors ??= new string?[values.Length])[index] = result.Error;
        }
    }
}

/// <summary>A field whose handler receives all the parents of a level and returns one value for each.</summary>
public sealed class GraphqlBatch<TParent, THandler, TArguments, T>(
    string name, GraphqlOutput<T> type, GraphqlInput<TArguments>? arguments, THandler handler,
    GraphqlResolve<THandler, VelaVector<TParent>, TArguments, VelaVector<T>> resolve, string? description = null)
    : GraphqlResolvedField<TParent, TArguments, T>(name, type, arguments, description)
{
    private protected override async ValueTask<GraphqlColumn> ResolveAsync(
        GraphqlContext context, GraphqlPlanField field, TParent[] parents, TArguments arguments)
    {
        string error;
        VelaVector<T>? values = null;
        try
        {
            var result = await resolve(handler, new VelaVector<TParent>(parents), arguments, context);
            error = result.IsFailure ? result.Error : "";
            if (result.TryGetValue(out values) && values.Count != parents.Length)
            {
                error = Hide(context, new InvalidOperationException($"The batch returned {values.Count} values for {parents.Length} parents."));
                values = null;
            }
        }
        catch (Exception exception)
        {
            error = Hide(context, exception);
        }

        if (values is not null)
        {
            return await CompleteAsync(context, field, [.. values], null);
        }

        var errors = new string[parents.Length];
        Array.Fill(errors, error);
        return await CompleteAsync(context, field, new T[parents.Length], errors);
    }
}

/// <summary>A field whose handler receives its arguments as JSON and returns JSON text.</summary>
internal sealed class GraphqlJsonField(string name, bool hasArguments, Func<string, string?> handler)
    : GraphqlResolvedField<GraphqlRoot, GraphqlNoArguments, string?>(name, GraphqlScalars.Json, null, null)
{
    internal override bool AcceptsAnyArgument => hasArguments;

    private protected override ValueTask<GraphqlColumn> ResolveAsync(
        GraphqlContext context, GraphqlPlanField field, GraphqlRoot[] parents, GraphqlNoArguments arguments)
    {
        try
        {
            return CompleteAsync(context, field, [handler(hasArguments ? GraphqlJson.WriteArguments(field.Arguments, context) : "{}")], null);
        }
        catch (Exception exception)
        {
            return CompleteAsync(context, field, [null], [Hide(context, exception)]);
        }
    }
}
