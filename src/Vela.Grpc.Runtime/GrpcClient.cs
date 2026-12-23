using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Grpc.Core;
using Grpc.Net.Client;
using Vela.Runtime;

namespace Vela.Grpc;

/// <summary>A connection to a gRPC server. Any number of calls can share it at the same time.</summary>
public sealed class GrpcClient : IDisposable
{
    private readonly GrpcChannel _channel;
    private readonly CallInvoker _invoker;

    private GrpcClient(string address, X509Certificate2? authority)
    {
        var handler = new SocketsHttpHandler
        {
            // One HTTP/2 connection carries about 100 calls at a time. Without this, the others wait.
            EnableMultipleHttp2Connections = true,
            PooledConnectionIdleTimeout = Timeout.InfiniteTimeSpan,
            KeepAlivePingDelay = TimeSpan.FromSeconds(60),
            KeepAlivePingTimeout = TimeSpan.FromSeconds(30)
        };
        if (authority is not null)
        {
            handler.SslOptions = new SslClientAuthenticationOptions
            {
                CertificateChainPolicy = new X509ChainPolicy
                {
                    TrustMode = X509ChainTrustMode.CustomRootTrust,
                    CustomTrustStore = { authority },
                    RevocationMode = X509RevocationMode.NoCheck
                }
            };
        }

        _channel = GrpcChannel.ForAddress(address, new GrpcChannelOptions { HttpHandler = handler, DisposeHttpClient = true });
        _invoker = _channel.CreateCallInvoker();
    }

    /// <summary>Prepares a connection to an address such as <c>https://orders.example.com</c>. The first call opens it.</summary>
    public static GrpcClient Connect(string address) => new(address, null);

    /// <summary>Prepares a connection that trusts only the servers with a certificate from one authority.</summary>
    /// <param name="address">An address that starts with <c>https://</c>.</param>
    /// <param name="authority">The path of the certificate of the authority, in PEM format.</param>
    public static GrpcClient ConnectTls(string address, string authority)
    {
        ArgumentNullException.ThrowIfNull(address);
        return address.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? new GrpcClient(address, X509CertificateLoader.LoadCertificateFromFile(authority))
            : throw new ArgumentException("grpc.connect_tls needs an address that starts with https://.", nameof(address));
    }

    /// <summary>Sends one request and waits for its response.</summary>
    public async Task<Result<TResponse, GrpcError>> CallAsync<TRequest, TResponse>(
        GrpcEndpoint<TRequest, TResponse> endpoint, TRequest request, int timeoutMilliseconds, VelaHashMap<string, string>? headers)
        where TRequest : class where TResponse : class
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        try
        {
            using var call = _invoker.AsyncUnaryCall(endpoint.Method, null, Options(timeoutMilliseconds, headers), request);
            return Result.Ok<TResponse, GrpcError>(await call.ResponseAsync.ConfigureAwait(false));
        }
        catch (RpcException exception)
        {
            return Result.Fail<TResponse, GrpcError>(GrpcError.From(exception.Status));
        }
    }

    /// <summary>Sends one request and returns a stream with its responses.</summary>
    public GrpcStreamCall<TRequest, TResponse> Read<TRequest, TResponse>(
        GrpcEndpoint<TRequest, TResponse> endpoint, TRequest request, int timeoutMilliseconds, VelaHashMap<string, string>? headers)
        where TRequest : class where TResponse : class
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        var call = _invoker.AsyncServerStreamingCall(endpoint.Method, null, Options(timeoutMilliseconds, headers), request);
        return new GrpcStreamCall<TRequest, TResponse>(call, null, call.ResponseStream);
    }

    /// <summary>Opens a call in which the client sends many messages.</summary>
    public GrpcStreamCall<TRequest, TResponse> Open<TRequest, TResponse>(
        GrpcEndpoint<TRequest, TResponse> endpoint, int timeoutMilliseconds, VelaHashMap<string, string>? headers)
        where TRequest : class where TResponse : class
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        var call = _invoker.AsyncDuplexStreamingCall(endpoint.Method, null, Options(timeoutMilliseconds, headers));
        return new GrpcStreamCall<TRequest, TResponse>(call, call.RequestStream, call.ResponseStream);
    }

    /// <summary>Closes the connection and cancels its calls.</summary>
    public void Dispose() => _channel.Dispose();

    private static CallOptions Options(int timeoutMilliseconds, VelaHashMap<string, string>? headers)
    {
        Metadata? metadata = null;
        if (headers is { Count: > 0 })
        {
            metadata = [];
            foreach (var (name, value) in headers)
            {
                metadata.Add(name.ToLowerInvariant(), value);
            }
        }

        return new CallOptions(metadata, timeoutMilliseconds > 0 ? DateTime.UtcNow.AddMilliseconds(timeoutMilliseconds) : null);
    }
}

/// <summary>An open call of a client. It must be read to its end or cancelled.</summary>
public sealed class GrpcStreamCall<TRequest, TResponse> : IDisposable where TRequest : class where TResponse : class
{
    private readonly IDisposable _call;
    private readonly IClientStreamWriter<TRequest>? _requests;
    private readonly IAsyncStreamReader<TResponse> _responses;
    private readonly SemaphoreSlim _sending = new(1);
    private Result<Option<TResponse>, GrpcError>? _end;
    private bool _finished;

    /// <param name="call">Ends the call when it is disposed.</param>
    /// <param name="requests">Where the client writes, or nothing if it has already sent its only request.</param>
    /// <param name="responses">The messages of the server.</param>
    internal GrpcStreamCall(IDisposable call, IClientStreamWriter<TRequest>? requests, IAsyncStreamReader<TResponse> responses)
    {
        _call = call;
        _requests = requests;
        _responses = responses;
        _finished = requests is null;
    }

    /// <summary>Sends a message, waiting while the server is busy.</summary>
    /// <returns><see langword="false"/> when the call has ended. <see cref="NextAsync"/> returns the reason.</returns>
    public async Task<bool> SendAsync(TRequest message)
    {
        await _sending.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_finished || _end is not null)
            {
                return false;
            }

            await _requests!.WriteAsync(message).ConfigureAwait(false);
            return true;
        }
        catch (Exception exception) when (exception is RpcException or InvalidOperationException or ObjectDisposedException)
        {
            return false;
        }
        finally
        {
            _sending.Release();
        }
    }

    /// <summary>Tells the server that there are no more messages. The responses can still arrive.</summary>
    public async Task FinishAsync()
    {
        await _sending.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_finished && _end is null)
            {
                _finished = true;
                await _requests!.CompleteAsync().ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is RpcException or InvalidOperationException or ObjectDisposedException)
        {
            // The call has ended, and NextAsync returns the reason.
        }
        finally
        {
            _sending.Release();
        }
    }

    /// <summary>Waits for the next message. It returns nothing at the end of the call.</summary>
    public async Task<Result<Option<TResponse>, GrpcError>> NextAsync()
    {
        if (_end is { } end)
        {
            return end;
        }

        try
        {
            if (await _responses.MoveNext(default).ConfigureAwait(false))
            {
                return Result.Ok<Option<TResponse>, GrpcError>(Option.Some(_responses.Current));
            }

            end = Result.Ok<Option<TResponse>, GrpcError>(Option.None<TResponse>());
        }
        catch (RpcException exception)
        {
            end = Result.Fail<Option<TResponse>, GrpcError>(GrpcError.From(exception.Status));
        }
        catch (ObjectDisposedException)
        {
            end = Result.Fail<Option<TResponse>, GrpcError>(new GrpcError("CANCELLED", "The call was cancelled."));
        }

        _end = end;
        _call.Dispose();
        return end;
    }

    /// <summary>Ends the call without waiting for the server.</summary>
    public void Dispose()
    {
        _end ??= Result.Fail<Option<TResponse>, GrpcError>(new GrpcError("CANCELLED", "The call was cancelled."));
        _call.Dispose();
    }
}
