using System.Threading.Channels;

namespace Vela.Runtime;

/// <summary>
/// Provides a typed communication channel for generated Vela programs, comparable to Go channels and Rust
/// <c>mpsc</c>. A capacity of zero (or no capacity) creates an unbounded channel; a positive capacity bounds
/// the buffer so fast producers apply backpressure to themselves instead of growing memory without limit.
/// </summary>
/// <typeparam name="T">The value type carried by the channel.</typeparam>
public sealed class VelaChannel<T>
{
    private readonly Channel<T> _channel;

    /// <summary>Initializes an unbounded channel.</summary>
    public VelaChannel()
        : this(0)
    {
    }

    /// <summary>Initializes a channel whose buffer holds at most <paramref name="capacity"/> values; zero means unbounded.</summary>
    /// <param name="capacity">The maximum buffered values, or zero for an unbounded channel.</param>
    public VelaChannel(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        _channel = capacity == 0
            ? Channel.CreateUnbounded<T>(new UnboundedChannelOptions { SingleReader = false, SingleWriter = false })
            : Channel.CreateBounded<T>(new BoundedChannelOptions(capacity) { SingleReader = false, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait });
    }

    /// <summary>Initializes a channel over another one, which decides how many values can wait.</summary>
    /// <param name="channel">The channel that holds the values.</param>
    public VelaChannel(Channel<T> channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        _channel = channel;
    }

    /// <summary>Gets the number of values currently buffered and available to receive.</summary>
    public int Count => _channel.Reader.Count;

    /// <summary>Attempts to send <paramref name="value"/> without waiting.</summary>
    /// <param name="value">The value to send.</param>
    /// <returns><see langword="true"/> when the value was accepted; <see langword="false"/> when the buffer is full or the channel is closed.</returns>
    public bool TrySend(T value) => _channel.Writer.TryWrite(value);

    /// <summary>Sends <paramref name="value"/>, waiting for buffer space while honoring <paramref name="cancellation"/>.</summary>
    /// <param name="value">The value to send.</param>
    /// <param name="cancellation">The cooperative cancellation handle.</param>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    /// <returns>A task that completes when the value has been accepted.</returns>
    public Task SendAsync(T value, VelaCancellation cancellation, string sourceLocation)
    {
        ArgumentNullException.ThrowIfNull(cancellation);

        // Most values find room. Only the others, and every failure, need the state of an async method.
        return !cancellation.IsCancellationRequested && _channel.Writer.TryWrite(value)
            ? Task.CompletedTask
            : WaitToSendAsync(value, cancellation, sourceLocation);
    }

    private async Task WaitToSendAsync(T value, VelaCancellation cancellation, string sourceLocation)
    {
        try
        {
            await _channel.Writer.WriteAsync(value, cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (cancellation.IsCancellationRequested)
        {
            throw new VelaCancellationException(sourceLocation, exception);
        }
        catch (ChannelClosedException exception)
        {
            throw new VelaConcurrencyException("Cannot send on a closed channel.", sourceLocation, exception);
        }
    }

    /// <summary>Attempts to receive a buffered value without waiting.</summary>
    /// <returns>An option containing the oldest buffered value, or an empty option when none is available.</returns>
    public Option<T> TryReceive() => _channel.Reader.TryRead(out var value)
        ? Option.Some(value)
        : Option.None<T>();

    /// <summary>Receives the oldest value, waiting for one while honoring <paramref name="cancellation"/>.</summary>
    /// <param name="cancellation">The cooperative cancellation handle.</param>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    /// <returns>A task containing the received value.</returns>
    public Task<T> ReceiveAsync(VelaCancellation cancellation, string sourceLocation)
    {
        ArgumentNullException.ThrowIfNull(cancellation);
        return !cancellation.IsCancellationRequested && _channel.Reader.TryRead(out var value)
            ? Task.FromResult(value)
            : WaitForValueAsync(cancellation, sourceLocation);
    }

    private async Task<T> WaitForValueAsync(VelaCancellation cancellation, string sourceLocation)
    {
        try
        {
            return await _channel.Reader.ReadAsync(cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (cancellation.IsCancellationRequested)
        {
            throw new VelaCancellationException(sourceLocation, exception);
        }
        catch (ChannelClosedException exception)
        {
            throw new VelaConcurrencyException("Cannot receive from a closed and drained channel.", sourceLocation, exception);
        }
    }

    /// <summary>Receives the oldest value, or nothing when the channel is closed and has no more values.</summary>
    /// <param name="cancellation">The cooperative cancellation handle.</param>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    public Task<Option<T>> NextAsync(VelaCancellation cancellation, string sourceLocation)
    {
        ArgumentNullException.ThrowIfNull(cancellation);
        return !cancellation.IsCancellationRequested && _channel.Reader.TryRead(out var value)
            ? Task.FromResult(Option.Some(value))
            : WaitForNextAsync(cancellation, sourceLocation);
    }

    private async Task<Option<T>> WaitForNextAsync(VelaCancellation cancellation, string sourceLocation)
    {
        try
        {
            while (await _channel.Reader.WaitToReadAsync(cancellation.Token).ConfigureAwait(false))
            {
                if (_channel.Reader.TryRead(out var value))
                {
                    return Option.Some(value);
                }
            }

            return Option.None<T>();
        }
        catch (OperationCanceledException exception) when (cancellation.IsCancellationRequested)
        {
            throw new VelaCancellationException(sourceLocation, exception);
        }
        catch (Exception exception) when (exception is not VelaRuntimeException)
        {
            // The producer closed the channel with an error.
            throw new VelaConcurrencyException($"The values of the channel stopped: {exception.Message}", sourceLocation, exception);
        }
    }

    /// <summary>Sends a value, waiting for buffer space.</summary>
    /// <param name="value">The value to send.</param>
    /// <param name="cancellation">Stops the wait.</param>
    public ValueTask WriteAsync(T value, CancellationToken cancellation) => _channel.Writer.WriteAsync(value, cancellation);

    /// <summary>Closes the channel because its values stopped arriving. Receivers get the error after the buffered values.</summary>
    public void Fail(Exception error) => _channel.Writer.TryComplete(error);

    /// <summary>Waits until a value can be received.</summary>
    /// <param name="cancellation">Stops the wait.</param>
    /// <returns><see langword="false"/> when the channel is closed and has no more values.</returns>
    public ValueTask<bool> WaitToReceiveAsync(CancellationToken cancellation) => _channel.Reader.WaitToReadAsync(cancellation);

    /// <summary>Closes the channel to new sends; buffered values remain available to receivers.</summary>
    public void Close() => _channel.Writer.TryComplete();
}
