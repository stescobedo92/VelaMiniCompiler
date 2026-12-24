using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Grpc.Core;
using Grpc.Net.Client;
using Vela.Runtime;

namespace Vela.Grpc;

/// <summary>A connection to a gRPC server. Any number of calls can share it at the same time.</summary>
public sealed class GrpcClient : IDisposable
{
    private static readonly GrpcError Closed = new("CANCELLED", "The client is closed.");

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
    /// <param name="address">The address of the server.</param>
    /// <param name="sourceLocation">The Vela source location as <c>file:line:column</c>, when known.</param>
    /// <exception cref="VelaNetworkException">The address is not valid. A server that does not answer is an error of the call.</exception>
    public static GrpcClient Connect(string address, string? sourceLocation = null)
    {
        try
        {
            return new GrpcClient(address, null);
        }
        catch (Exception error) when (VelaNetworkFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>Prepares a connection that trusts only the servers with a certificate from one authority.</summary>
    /// <param name="address">An address that starts with <c>https://</c>.</param>
    /// <param name="authority">The path of the certificate of the authority, in PEM format.</param>
    /// <param name="sourceLocation">The Vela source location as <c>file:line:column</c>, when known.</param>
    /// <exception cref="VelaNetworkException">The address is not valid, or the certificate cannot be read.</exception>
    public static GrpcClient ConnectTls(string address, string authority, string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (!address.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            throw new VelaNetworkException("grpc.connect_tls needs an address that starts with https://.", sourceLocation);
        }

        try
        {
            return new GrpcClient(address, X509CertificateLoader.LoadCertificateFromFile(authority));
        }
        catch (Exception error) when (VelaNetworkFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>Sends one request and waits for its response.</summary>
    public async Task<Result<TResponse, GrpcError>> CallAsync<TRequest, TResponse>(
        GrpcEndpoint<TRequest, TResponse> endpoint, TRequest request, int timeoutMilliseconds, VelaHashMap<string, string>? headers)
        where TRequest : class where TResponse : class
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (Options(timeoutMilliseconds, headers, out var options) is { } mistake)
        {
            return Result.Fail<TResponse, GrpcError>(mistake);
        }

        try
        {
            using var call = _invoker.AsyncUnaryCall(endpoint.Method, null, options, request);
            return Result.Ok<TResponse, GrpcError>(await call.ResponseAsync.ConfigureAwait(false));
        }
        catch (RpcException exception)
        {
            return Result.Fail<TResponse, GrpcError>(GrpcError.From(exception.Status));
        }
        catch (ObjectDisposedException)
        {
            return Result.Fail<TResponse, GrpcError>(Closed);
        }
    }

    /// <summary>Sends one request and returns a stream with its responses.</summary>
    public GrpcStreamCall<TRequest, TResponse> Read<TRequest, TResponse>(
        GrpcEndpoint<TRequest, TResponse> endpoint, TRequest request, int timeoutMilliseconds, VelaHashMap<string, string>? headers)
        where TRequest : class where TResponse : class
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (Options(timeoutMilliseconds, headers, out var options) is { } mistake)
        {
            return new GrpcStreamCall<TRequest, TResponse>(mistake);
        }

        try
        {
            var call = _invoker.AsyncServerStreamingCall(endpoint.Method, null, options, request);
            return new GrpcStreamCall<TRequest, TResponse>(call, null, call.ResponseStream);
        }
        catch (ObjectDisposedException)
        {
            return new GrpcStreamCall<TRequest, TResponse>(Closed);
        }
    }

    /// <summary>Opens a call in which the client sends many messages.</summary>
    public GrpcStreamCall<TRequest, TResponse> Open<TRequest, TResponse>(
        GrpcEndpoint<TRequest, TResponse> endpoint, int timeoutMilliseconds, VelaHashMap<string, string>? headers)
        where TRequest : class where TResponse : class
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (Options(timeoutMilliseconds, headers, out var options) is { } mistake)
        {
            return new GrpcStreamCall<TRequest, TResponse>(mistake);
        }

        try
        {
            var call = _invoker.AsyncDuplexStreamingCall(endpoint.Method, null, options);
            return new GrpcStreamCall<TRequest, TResponse>(call, call.RequestStream, call.ResponseStream);
        }
        catch (ObjectDisposedException)
        {
            return new GrpcStreamCall<TRequest, TResponse>(Closed);
        }
    }

    /// <summary>Closes the connection and cancels its calls.</summary>
    public void Dispose() => _channel.Dispose();

    /// <summary>Creates the options of a call.</summary>
    /// <returns>Why the call cannot start, or nothing.</returns>
    private static GrpcError? Options(int timeoutMilliseconds, VelaHashMap<string, string>? headers, out CallOptions options)
    {
        options = default;
        if (timeoutMilliseconds < 0)
        {
            // A program that subtracts the time already used can reach this. Only 0 means that there is no limit.
            return new GrpcError("DEADLINE_EXCEEDED", "The time limit had already passed.");
        }

        Metadata? metadata = null;
        if (headers is { Count: > 0 })
        {
            metadata = [];
            foreach (var (name, value) in headers)
            {
                if (GrpcHeaders.Add(metadata, name, value) is { } mistake)
                {
                    return new GrpcError("INVALID_ARGUMENT", mistake);
                }
            }
        }

        options = new CallOptions(metadata, timeoutMilliseconds > 0 ? DateTime.UtcNow.AddMilliseconds(timeoutMilliseconds) : null);
        return null;
    }
}

/// <summary>An open call of a client. It must be read to its end or cancelled.</summary>
public sealed class GrpcStreamCall<TRequest, TResponse> : IDisposable where TRequest : class where TResponse : class
{
    private readonly IDisposable? _call;
    private readonly IClientStreamWriter<TRequest>? _requests;
    private readonly IAsyncStreamReader<TResponse>? _responses;
    private readonly SemaphoreSlim _sending = new(1);
    private volatile bool _hasEnded;
    private GrpcError? _error;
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

    /// <summary>Creates a call that could not start.</summary>
    internal GrpcStreamCall(GrpcError error)
    {
        _finished = true;
        _error = error;
        _hasEnded = true;
    }

    /// <summary>Sends a message, waiting while the server is busy.</summary>
    /// <returns><see langword="false"/> when the call has ended. <see cref="NextAsync"/> returns the reason.</returns>
    public async Task<bool> SendAsync(TRequest message)
    {
        await _sending.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_finished || _hasEnded)
            {
                return false;
            }

            await _requests!.WriteAsync(message).ConfigureAwait(false);
            return true;
        }
        catch (GrpcRejection exception)
        {
            // The message cannot be written, for example because it has too many levels.
            End(GrpcError.From(exception.Status));
            return false;
        }
        catch (Exception exception) when (IsEnd(exception))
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
            if (!_finished && !_hasEnded)
            {
                _finished = true;
                await _requests!.CompleteAsync().ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (IsEnd(exception))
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
        if (!_hasEnded)
        {
            try
            {
                if (await _responses!.MoveNext(default).ConfigureAwait(false))
                {
                    return Result.Ok<Option<TResponse>, GrpcError>(Option.Some(_responses.Current));
                }

                End(null);
            }
            catch (RpcException exception)
            {
                End(GrpcError.From(exception.Status));
            }
            catch (ObjectDisposedException)
            {
                Dispose();
            }
        }

        return _error is null ? Result.Ok<Option<TResponse>, GrpcError>(Option.None<TResponse>()) : Result.Fail<Option<TResponse>, GrpcError>(_error);
    }

    /// <summary>Ends the call without waiting for the server.</summary>
    public void Dispose() => End(new GrpcError("CANCELLED", "The call was cancelled."));

    /// <summary>Keeps the first reason why the call ended.</summary>
    private void End(GrpcError? error)
    {
        lock (_sending)
        {
            if (!_hasEnded)
            {
                _error = error;
                _hasEnded = true;
            }
        }

        _call?.Dispose();
    }

    /// <summary>
    /// Returns whether a send failed because the call has ended. A send that waits while the server is busy gets the error of
    /// the connection, and not the one of the call.
    /// </summary>
    private static bool IsEnd(Exception exception) =>
        exception is RpcException or InvalidOperationException or IOException or HttpRequestException or OperationCanceledException;
}
