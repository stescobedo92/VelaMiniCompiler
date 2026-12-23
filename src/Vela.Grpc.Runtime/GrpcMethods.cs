using System.Runtime.ExceptionServices;
using System.Threading.Channels;
using Grpc.AspNetCore.Server.Model;
using Grpc.Core;
using Vela.Grpc.Protobuf;
using Vela.Runtime;

namespace Vela.Grpc;

/// <summary>Answers a call with one request and one response.</summary>
public delegate ValueTask<Result<TResponse, GrpcError>> GrpcUnaryHandler<in THandler, in TRequest, TResponse>(
    THandler handler, TRequest request, GrpcCall call);

/// <summary>Answers a call with one request and many responses. The call ends when the handler returns.</summary>
public delegate Task<Option<GrpcError>> GrpcServerStreamHandler<in THandler, in TRequest, TResponse>(
    THandler handler, TRequest request, VelaChannel<TResponse> replies, GrpcCall call);

/// <summary>Answers a call with many requests and one response.</summary>
public delegate Task<Result<TResponse, GrpcError>> GrpcClientStreamHandler<in THandler, TRequest, TResponse>(
    THandler handler, VelaChannel<TRequest> requests, GrpcCall call);

/// <summary>Answers a call in which both sides send many messages.</summary>
public delegate Task<Option<GrpcError>> GrpcDuplexHandler<in THandler, TRequest, TResponse>(
    THandler handler, VelaChannel<TRequest> requests, VelaChannel<TResponse> replies, GrpcCall call);

/// <summary>The service that ASP.NET Core sees. Its methods are the ones registered in a <see cref="GrpcServer"/>.</summary>
internal sealed class VelaGrpcService;

internal sealed class GrpcMethodProvider(IReadOnlyCollection<GrpcMethod> methods) : IServiceMethodProvider<VelaGrpcService>
{
    public void OnServiceMethodDiscovery(ServiceMethodProviderContext<VelaGrpcService> context)
    {
        foreach (var method in methods)
        {
            method.Bind(context);
        }
    }
}

internal abstract class GrpcMethod(GrpcServer server, string name, GrpcKind kind)
{
    // Enough to keep both sides busy without holding many messages for a slow one. Large messages have a lower limit.
    protected const int Buffer = 16;

    protected GrpcServer Server { get; } = server;
    public string FullName { get; } = name;
    public string Package => FullName[..Math.Max(FullName.LastIndexOf('.', FullName.IndexOf('/')), 0)];
    public string Service => FullName[(FullName.LastIndexOf('.', FullName.IndexOf('/')) + 1)..FullName.IndexOf('/')];
    public string Method => FullName[(FullName.IndexOf('/') + 1)..];
    public GrpcKind Kind { get; } = kind;
    public abstract (string Name, GrpcDefinition Definition) Request { get; }
    public abstract (string Name, GrpcDefinition Definition) Response { get; }

    public abstract void Bind(ServiceMethodProviderContext<VelaGrpcService> context);

    /// <summary>Hides the exceptions of a handler from the client, since their text can contain paths or SQL.</summary>
    protected RpcException Translate(Exception exception, GrpcCall call, ServerCallContext context)
    {
        if (exception is GrpcRejection known)
        {
            return known;
        }

        if (call.Token.IsCancellationRequested && exception is OperationCanceledException or VelaCancellationException or IOException or InvalidOperationException or RpcException { StatusCode: StatusCode.Cancelled })
        {
            return new RpcException(context.CancellationToken.IsCancellationRequested
                ? new Status(StatusCode.Cancelled, "The call was cancelled.")
                : new Status(StatusCode.Unavailable, "The server is stopping."));
        }

        Server.Report(FullName, exception);
        return new RpcException(new Status(StatusCode.Internal, "The call could not be completed."));
    }

    /// <summary>Sends every reply of the handler. It ends only after the handler, which uses the call until then.</summary>
    protected static async Task SendAsync<TResponse>(
        IServerStreamWriter<GrpcMessage<TResponse>> stream, GrpcCall call, Func<VelaChannel<TResponse>, Task<Option<GrpcError>>> handle)
        where TResponse : class
    {
        var waiting = new GrpcOutbox<TResponse>(Buffer);
        var replies = new VelaChannel<TResponse>(waiting);
        var message = new GrpcMessage<TResponse>();
        var handling = HandleAsync();
        try
        {
            while (await replies.WaitToReceiveAsync(call.Token))
            {
                if (replies.TryReceive().TryGetValue(out var reply))
                {
                    waiting.Taken();
                    message.Value = reply;
                    await stream.WriteAsync(message, call.Token);
                    message.Value = null;
                    waiting.Sent(message.Size);
                }
            }
        }
        catch (Exception)
        {
            call.Cancel();
            replies.Close();
            await ((Task)handling).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            throw;
        }

        if ((await handling).TryGetValue(out var error))
        {
            throw error.ToException();
        }

        async Task<Option<GrpcError>> HandleAsync()
        {
            try
            {
                return await handle(replies);
            }
            finally
            {
                replies.Close();
            }
        }
    }
}

/// <summary>Moves the messages of a client to a channel while the handler runs.</summary>
internal sealed class GrpcRequests<T> : IAsyncDisposable where T : class
{
    private readonly CancellationTokenSource _source;
    private readonly GrpcInbox<T> _waiting;
    private readonly GrpcCall _call;
    private readonly Task _reading;
    private GrpcRejection? _invalid;

    public GrpcRequests(IAsyncStreamReader<GrpcMessage<T>> stream, GrpcCall call, int buffer)
    {
        _source = CancellationTokenSource.CreateLinkedTokenSource(call.Token);
        _waiting = new GrpcInbox<T>(buffer);
        _call = call;
        Channel = new VelaChannel<T>(_waiting);
        _reading = ReadAsync(stream);
    }

    public VelaChannel<T> Channel { get; }

    /// <summary>Stops reading, and reports a message that was not valid even if the handler ignored it.</summary>
    public async Task FinishAsync()
    {
        await DisposeAsync();
        if (_invalid is not null)
        {
            ExceptionDispatchInfo.Throw(_invalid);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_reading.IsCompleted)
        {
            await _source.CancelAsync();
            await _reading;
        }

        _source.Dispose();
    }

    private async Task ReadAsync(IAsyncStreamReader<GrpcMessage<T>> stream)
    {
        try
        {
            while (await stream.MoveNext(_source.Token))
            {
                var message = stream.Current.Take(out var size);
                await _waiting.WriteAsync(message, size, _source.Token);
            }

            _waiting.Complete();
        }
        catch (ChannelClosedException)
        {
            // The handler does not want more messages.
        }
        catch (Exception exception)
        {
            // The messages of a client come only from the reader, so its error says nothing about the server.
            _invalid = exception is RpcException { StatusCode: not StatusCode.Cancelled } invalid ? new GrpcRejection(invalid.Status) : null;
            if (exception is IOException)
            {
                // The client left, but ASP.NET Core can cancel the call a moment later. The handler must not see that as a failure.
                _call.Cancel();
            }

            _waiting.Complete(_invalid ?? exception);
        }
    }
}

internal abstract class GrpcMethod<TRequest, TResponse>(GrpcServer server, GrpcEndpoint<TRequest, TResponse> endpoint)
    : GrpcMethod(server, endpoint.Name, endpoint.Kind) where TRequest : class where TResponse : class
{
    public override (string Name, GrpcDefinition Definition) Request => (Endpoint.Request.Name, Endpoint.Request.Definition);
    public override (string Name, GrpcDefinition Definition) Response => (Endpoint.Response.Name, Endpoint.Response.Definition);

    protected GrpcEndpoint<TRequest, TResponse> Endpoint { get; } = endpoint;

    /// <summary>Describes the method for ASP.NET Core. The messages of a stream arrive or leave with their size.</summary>
    protected Method<TBoundRequest, TBoundResponse> Describe<TBoundRequest, TBoundResponse>(
        MethodType type, Func<DeserializationContext, TBoundRequest> read, Action<TBoundResponse, SerializationContext> write) =>
        new(type, Endpoint.Method.ServiceName, Endpoint.Method.Name,
            new Marshaller<TBoundRequest>(static (_, _) => throw new NotSupportedException(), read),
            new Marshaller<TBoundResponse>(write, static _ => throw new NotSupportedException()));

    protected TRequest Read(DeserializationContext context)
    {
        try
        {
            return Endpoint.Request.Read(context);
        }
        catch (ProtoException exception)
        {
            throw new GrpcRejection(new Status(StatusCode.InvalidArgument, exception.Message));
        }
    }

    protected GrpcMessage<TRequest> ReadMessage(DeserializationContext context)
    {
        // The message is read on one thread and without waiting, so everything allocated in between belongs to it.
        var before = GC.GetAllocatedBytesForCurrentThread();
        var message = Read(context);
        return GrpcMessage<TRequest>.Hold(message, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    protected void Write(TResponse message, SerializationContext context) => WriteSize(message, context);

    protected void WriteMessage(GrpcMessage<TResponse> message, SerializationContext context) => message.Size = WriteSize(message.Value!, context);

    private int WriteSize(TResponse message, SerializationContext context)
    {
        try
        {
            return Endpoint.Response.Write(message, context);
        }
        catch (ProtoException exception)
        {
            Server.Report(FullName, exception);
            throw new GrpcRejection(new Status(StatusCode.Internal, exception.Message));
        }
    }
}

internal sealed class GrpcUnaryMethod<THandler, TRequest, TResponse>(
    GrpcServer server, GrpcEndpoint<TRequest, TResponse> endpoint, THandler handler,
    GrpcUnaryHandler<THandler, TRequest, TResponse> handle, bool isOpen = false)
    : GrpcMethod<TRequest, TResponse>(server, endpoint)
    where TRequest : class where TResponse : class
{
    public override void Bind(ServiceMethodProviderContext<VelaGrpcService> context) =>
        context.AddUnaryMethod(Describe<TRequest, TResponse>(MethodType.Unary, Read, Write), [], AnswerAsync);

    private async Task<TResponse> AnswerAsync(VelaGrpcService service, TRequest message, ServerCallContext context)
    {
        using var call = new GrpcCall(context, FullName, default);
        try
        {
            if (!isOpen)
            {
                await Server.CheckAsync(call);
            }

            var result = await handle(handler, message, call);
            return result.TryGetValue(out var reply) ? reply : throw result.Error.ToException();
        }
        catch (Exception exception)
        {
            throw Translate(exception, call, context);
        }
    }
}

internal sealed class GrpcServerStreamMethod<THandler, TRequest, TResponse>(
    GrpcServer server, GrpcEndpoint<TRequest, TResponse> endpoint, THandler handler,
    GrpcServerStreamHandler<THandler, TRequest, TResponse> handle)
    : GrpcMethod<TRequest, TResponse>(server, endpoint)
    where TRequest : class where TResponse : class
{
    public override void Bind(ServiceMethodProviderContext<VelaGrpcService> context) =>
        context.AddServerStreamingMethod(Describe<TRequest, GrpcMessage<TResponse>>(MethodType.ServerStreaming, Read, WriteMessage), [], AnswerAsync);

    private async Task AnswerAsync(VelaGrpcService service, TRequest message, IServerStreamWriter<GrpcMessage<TResponse>> stream, ServerCallContext context)
    {
        using var call = new GrpcCall(context, FullName, Server.Stopping);
        try
        {
            await Server.CheckAsync(call);
            await SendAsync<TResponse>(stream, call, replies => handle(handler, message, replies, call));
        }
        catch (Exception exception)
        {
            throw Translate(exception, call, context);
        }
    }
}

internal sealed class GrpcClientStreamMethod<THandler, TRequest, TResponse>(
    GrpcServer server, GrpcEndpoint<TRequest, TResponse> endpoint, THandler handler,
    GrpcClientStreamHandler<THandler, TRequest, TResponse> handle)
    : GrpcMethod<TRequest, TResponse>(server, endpoint)
    where TRequest : class where TResponse : class
{
    public override void Bind(ServiceMethodProviderContext<VelaGrpcService> context) =>
        context.AddClientStreamingMethod(Describe<GrpcMessage<TRequest>, TResponse>(MethodType.ClientStreaming, ReadMessage, Write), [], AnswerAsync);

    private async Task<TResponse> AnswerAsync(VelaGrpcService service, IAsyncStreamReader<GrpcMessage<TRequest>> stream, ServerCallContext context)
    {
        using var call = new GrpcCall(context, FullName, Server.Stopping);
        try
        {
            await Server.CheckAsync(call);
            await using var requests = new GrpcRequests<TRequest>(stream, call, Buffer);
            Result<TResponse, GrpcError> result;
            try
            {
                result = await handle(handler, requests.Channel, call);
            }
            finally
            {
                await requests.FinishAsync();
            }

            return result.TryGetValue(out var reply) ? reply : throw result.Error.ToException();
        }
        catch (Exception exception)
        {
            throw Translate(exception, call, context);
        }
    }
}

internal sealed class GrpcDuplexMethod<THandler, TRequest, TResponse>(
    GrpcServer server, GrpcEndpoint<TRequest, TResponse> endpoint, THandler handler,
    GrpcDuplexHandler<THandler, TRequest, TResponse> handle)
    : GrpcMethod<TRequest, TResponse>(server, endpoint)
    where TRequest : class where TResponse : class
{
    public override void Bind(ServiceMethodProviderContext<VelaGrpcService> context) =>
        context.AddDuplexStreamingMethod(Describe<GrpcMessage<TRequest>, GrpcMessage<TResponse>>(MethodType.DuplexStreaming, ReadMessage, WriteMessage), [], AnswerAsync);

    private async Task AnswerAsync(
        VelaGrpcService service, IAsyncStreamReader<GrpcMessage<TRequest>> stream, IServerStreamWriter<GrpcMessage<TResponse>> output, ServerCallContext context)
    {
        using var call = new GrpcCall(context, FullName, Server.Stopping);
        try
        {
            await Server.CheckAsync(call);
            await using var requests = new GrpcRequests<TRequest>(stream, call, Buffer);
            try
            {
                await SendAsync<TResponse>(output, call, replies => handle(handler, requests.Channel, replies, call));
            }
            finally
            {
                await requests.FinishAsync();
            }
        }
        catch (Exception exception)
        {
            throw Translate(exception, call, context);
        }
    }
}
