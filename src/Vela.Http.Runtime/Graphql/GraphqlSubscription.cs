using Vela.Runtime;

namespace Vela.Http.Graphql;

/// <summary>A field that sends a value to the client whenever its channel receives one.</summary>
public abstract class GraphqlSubscriptionField : GraphqlField<GraphqlRoot>
{
    private protected GraphqlSubscriptionField(string name, GraphqlType type, string? description) : base(name, type, description, null)
    {
    }

    internal override ValueTask<GraphqlColumn> ExecuteAsync(GraphqlContext context, GraphqlPlanField field, GraphqlRoot[] parents) =>
        throw new InvalidOperationException("A subscription is a stream.");

    /// <summary>Opens the stream. Returns the error that the client sees instead if it cannot be opened.</summary>
    internal abstract Task<(GraphqlStream? Stream, string? Error)> SubscribeAsync(GraphqlContext context, GraphqlPlanField field);
}

/// <summary>An open subscription. Disposing it closes the channel, so the program that sends to it can stop.</summary>
internal abstract class GraphqlStream : IDisposable
{
    /// <summary>Waits for a value. Returns false when the channel is closed and empty.</summary>
    public abstract ValueTask<bool> WaitAsync(CancellationToken cancellation);

    /// <summary>Takes the next value, or returns null if another reader took it.</summary>
    public abstract Task<GraphqlColumn>? Next(GraphqlContext context);
    public abstract void Dispose();
}

/// <inheritdoc />
public sealed class GraphqlSubscription<THandler, TArguments, T>(
    string name, GraphqlOutput<T> type, GraphqlInput<TArguments>? arguments, THandler handler,
    GraphqlResolve<THandler, GraphqlRoot, TArguments, VelaChannel<T>> resolve, string? description = null)
    : GraphqlSubscriptionField(name, type.Type, description)
{
    internal override GraphqlInputField[] Arguments => arguments?.Type.Named.Inputs!.Value ?? [];

    internal override async Task<(GraphqlStream? Stream, string? Error)> SubscribeAsync(GraphqlContext context, GraphqlPlanField field)
    {
        try
        {
            var values = arguments is null ? default!
                : arguments.Read(new GraphqlValue(GraphqlValueKind.Object, "", field.Location) { Fields = field.Arguments }, context);
            var result = await resolve(handler, default, values, context);
            return result.TryGetValue(out var channel) ? (new Stream(type, field, channel), null) : (null, result.Error);
        }
        catch (GraphqlInputException exception)
        {
            return (null, exception.Message);
        }
        catch (Exception exception) when (!context.Cancellation.IsCancellationRequested)
        {
            context.Report(Name, exception);
            return (null, GraphqlResolvedField<GraphqlRoot, TArguments, T>.InternalError);
        }
    }

    private sealed class Stream(GraphqlOutput<T> type, GraphqlPlanField field, VelaChannel<T> channel) : GraphqlStream
    {
        public override ValueTask<bool> WaitAsync(CancellationToken cancellation) => channel.WaitToReceiveAsync(cancellation);

        public override Task<GraphqlColumn>? Next(GraphqlContext context) =>
            channel.TryReceive().TryGetValue(out var value) ? type.ExecuteAsync(context, field, [value]).AsTask() : null;

        public override void Dispose() => channel.Close();
    }
}
