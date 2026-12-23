using Grpc.Core;
using Vela.Runtime;

namespace Vela.Grpc;

/// <summary>What a handler can know about the call that it answers.</summary>
public sealed class GrpcCall : IDisposable
{
    private readonly CancellationTokenSource? _source;
    private ServerCallContext? _context;
    private VelaCancellation? _cancellation;

    /// <param name="context">The call.</param>
    /// <param name="method">The name with which the program registered the method. The path of the request can differ in case.</param>
    /// <param name="stopping">Ends the call when the server stops. A call without streams can finish.</param>
    internal GrpcCall(ServerCallContext context, string method, CancellationToken stopping)
    {
        _context = context;
        Method = method;
        _source = stopping.CanBeCanceled ? CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken, stopping) : null;
        Token = _source?.Token ?? context.CancellationToken;
    }

    internal CancellationToken Token { get; }

    // The server reuses its objects for the next call, which can belong to somebody else.
    private ServerCallContext Context => _context ?? throw new VelaNetworkException("The call has already ended.");

    /// <summary>Gets the method, such as <c>shop.Orders/Get</c>.</summary>
    public string Method { get; }

    /// <summary>Gets the address of the client.</summary>
    public string Peer => Context.Peer;

    /// <summary>Gets a handle that is cancelled when the client leaves or its deadline passes.</summary>
    public VelaCancellation Cancellation => _cancellation ??= VelaCancellation.Link(Token);

    /// <summary>Returns the value of a header, or empty text.</summary>
    public string Header(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var entry = Context.RequestHeaders.Get(name.ToLowerInvariant());
        return entry is null || entry.IsBinary ? "" : entry.Value;
    }

    /// <summary>Sends a header after the response.</summary>
    /// <exception cref="VelaNetworkException">HTTP does not allow the name or the value.</exception>
    public void Trailer(string name, string value, string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(value);
        lock (this)
        {
            if (GrpcHeaders.Add(Context.ResponseTrailers, name, value) is { } mistake)
            {
                throw new VelaNetworkException(mistake, sourceLocation);
            }
        }
    }

    internal void Cancel() => _source?.Cancel();

    /// <inheritdoc />
    public void Dispose()
    {
        _context = null;
        _cancellation?.Dispose();
        _source?.Dispose();
    }
}
