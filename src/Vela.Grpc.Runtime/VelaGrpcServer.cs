using System.Collections.Concurrent;
using System.Net;
using System.Security.Authentication;
using System.Text;
using Grpc.AspNetCore.Server.Model;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Vela.Grpc.Protocol;
using Vela.Runtime;

namespace Vela.Grpc;

/// <summary>A gRPC server. Its methods, checks and options are fixed when it starts.</summary>
public sealed class GrpcServer : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, Func<string, string>> _handlers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, GrpcMethod> _methods = new(StringComparer.Ordinal);
    private readonly List<Func<GrpcCall, ValueTask<Option<GrpcError>>>> _checks = [];
    private readonly string _host;
    private readonly int _requestedPort;
    private (string Certificate, string Password)? _tls;
    private int _maximumMessageBytes = 4 * 1024 * 1024;
    private Action<string, string>? _onError;
    private GrpcHealth? _health;
    private WebApplication? _app;
    private int _port;

    // Where the program made its last call, which a mistake in the configuration names.
    private string? _location;

    internal GrpcServer(string host, int port, string? sourceLocation = null)
    {
        _location = sourceLocation;
        RequireText(host, "address of the server");
        _host = host;
        _requestedPort = port;
    }

    /// <summary>Gets a token that is cancelled when the server begins to stop.</summary>
    internal CancellationToken Stopping { get; private set; }

    /// <summary>Creates a gRPC server.</summary>
    public static GrpcServer Create(string host, int port, string? sourceLocation = null) => new(host, port, sourceLocation);

    /// <summary>
    /// Remembers where the program configures the server. The generated code calls it before each operation, so a mistake
    /// names its line, and an operation that has none only writes one field.
    /// </summary>
    /// <param name="sourceLocation">The Vela source location as <c>file:line:column</c>.</param>
    public GrpcServer At(string sourceLocation)
    {
        _location = sourceLocation;
        return this;
    }

    private VelaNetworkException Mistake(string message) => new(message, _location);

    private void RequireText(string? value, string name) => VelaNetworkFailure.RequireText(value, name, _location);

    /// <summary>Maps a fully-qualified method such as <c>hello.Greeter/SayHello</c>.</summary>
    public void Map(string method, Func<string, string> handler)
    {
        BeforeStart();
        RequireText(method, "name of the method");
        ArgumentNullException.ThrowIfNull(handler);
        _handlers[method] = handler;
    }

    /// <summary>Answers a method that has one request and one response.</summary>
    public void Unary<THandler, TRequest, TResponse>(
        GrpcEndpoint<TRequest, TResponse> endpoint, THandler handler, GrpcUnaryHandler<THandler, TRequest, TResponse> handle)
        where TRequest : class where TResponse : class =>
        Add(new GrpcUnaryMethod<THandler, TRequest, TResponse>(this, endpoint, handler, handle));

    /// <summary>Answers a method that has one request and many responses.</summary>
    public void ServerStream<THandler, TRequest, TResponse>(
        GrpcEndpoint<TRequest, TResponse> endpoint, THandler handler, GrpcServerStreamHandler<THandler, TRequest, TResponse> handle)
        where TRequest : class where TResponse : class =>
        Add(new GrpcServerStreamMethod<THandler, TRequest, TResponse>(this, endpoint, handler, handle));

    /// <summary>Answers a method that has many requests and one response.</summary>
    public void ClientStream<THandler, TRequest, TResponse>(
        GrpcEndpoint<TRequest, TResponse> endpoint, THandler handler, GrpcClientStreamHandler<THandler, TRequest, TResponse> handle)
        where TRequest : class where TResponse : class =>
        Add(new GrpcClientStreamMethod<THandler, TRequest, TResponse>(this, endpoint, handler, handle));

    /// <summary>Answers a method in which both sides send many messages.</summary>
    public void Duplex<THandler, TRequest, TResponse>(
        GrpcEndpoint<TRequest, TResponse> endpoint, THandler handler, GrpcDuplexHandler<THandler, TRequest, TResponse> handle)
        where TRequest : class where TResponse : class =>
        Add(new GrpcDuplexMethod<THandler, TRequest, TResponse>(this, endpoint, handler, handle));

    /// <summary>Runs before every call, except the health service. An error rejects the call.</summary>
    public void Before(Func<GrpcCall, Option<GrpcError>> check)
    {
        BeforeStart();
        ArgumentNullException.ThrowIfNull(check);
        _checks.Add(call => new ValueTask<Option<GrpcError>>(check(call)));
    }

    /// <summary>Runs before every call, except the health service. An error rejects the call.</summary>
    public void BeforeAsync(Func<GrpcCall, Task<Option<GrpcError>>> check)
    {
        BeforeStart();
        ArgumentNullException.ThrowIfNull(check);
        _checks.Add(call => new ValueTask<Option<GrpcError>>(check(call)));
    }

    /// <summary>Accepts only TLS connections, with a PKCS#12 certificate.</summary>
    public void UseTls(string certificate, string password)
    {
        BeforeStart();
        RequireText(certificate, "path of the certificate");
        _tls = (Path.GetFullPath(certificate), password);
    }

    /// <summary>Sets the largest message that the server receives or sends.</summary>
    public void SetMaxMessageBytes(int bytes)
    {
        BeforeStart();
        if (bytes < 1024)
        {
            throw Mistake($"The largest message needs at least 1024 bytes, but received {bytes}.");
        }

        _maximumMessageBytes = bytes;
    }

    /// <summary>Receives the method and the message of each exception that a client only sees as INTERNAL.</summary>
    public void OnError(Action<string, string> handler)
    {
        BeforeStart();
        ArgumentNullException.ThrowIfNull(handler);
        _onError = handler;
    }

    /// <summary>Adds the standard health service, which answers without the checks of <see cref="Before"/>.</summary>
    public void Health()
    {
        BeforeStart();
        if (_health is not null)
        {
            return;
        }

        var health = new GrpcHealth();
        var endpoint = new GrpcEndpoint<GrpcHealthRequest, GrpcHealthResponse>(
            "grpc.health.v1.Health/Check", GrpcKind.Unary, GrpcHealth.Request, GrpcHealth.Response);
        Add(new GrpcUnaryMethod<GrpcHealth, GrpcHealthRequest, GrpcHealthResponse>(
            this, endpoint, health, static (health, request, _) => health.CheckAsync(request.Service), isOpen: true));
        _health = health;
    }

    /// <summary>Changes the answer of the health service. An empty name means the whole server.</summary>
    public void SetHealth(string service, bool isServing)
    {
        ArgumentNullException.ThrowIfNull(service);
        (_health ?? throw Mistake("Call grpc.health before grpc.set_health.")).Set(service, isServing);
    }

    /// <summary>Returns the <c>.proto</c> file of a package, for the clients written in other languages.</summary>
    public string Proto(string package)
    {
        ArgumentNullException.ThrowIfNull(package);
        var methods = _methods.Values.Where(method => method.Package == package).ToArray();
        if (methods.Length == 0)
        {
            throw Mistake($"The server has no methods in the package '{package}'.");
        }

        var file = new StringBuilder();
        foreach (var service in methods.GroupBy(static method => method.Service))
        {
            file.Append("\nservice ").Append(service.Key).Append(" {\n");
            foreach (var method in service)
            {
                file.Append("  rpc ").Append(method.Method)
                    .Append(method.Kind is GrpcKind.ClientStream or GrpcKind.Duplex ? "(stream " : "(").Append(method.Request.Name)
                    .Append(method.Kind is GrpcKind.ServerStream or GrpcKind.Duplex ? ") returns (stream " : ") returns (").Append(method.Response.Name)
                    .Append(");\n");
            }

            file.Append("}\n");
        }

        var written = new HashSet<GrpcDefinition>();
        var pending = new Queue<GrpcDefinition>(methods.SelectMany(static method => new[] { method.Request.Definition, method.Response.Definition }));
        while (pending.TryDequeue(out var definition))
        {
            if (!written.Add(definition))
            {
                continue;
            }

            file.Append('\n').Append(definition.Text);
            foreach (var used in definition.Uses)
            {
                pending.Enqueue(used);
            }
        }

        var header = new StringBuilder("syntax = \"proto3\";\n");
        if (package.Length > 0)
        {
            header.Append("\npackage ").Append(package).Append(";\n");
        }

        if (written.Any(static definition => definition.Text.Contains(" .google.protobuf.Empty ", StringComparison.Ordinal)))
        {
            header.Append("\nimport \"google/protobuf/empty.proto\";\n");
        }

        return header.Append(file).ToString();
    }

    /// <summary>Starts the server and returns the bound port.</summary>
    public int Start()
    {
        if (_app is not null)
        {
            return _port;
        }

        try
        {
            return Listen();
        }
        catch (Exception error) when (VelaNetworkFailure.Translate(error, _location) is { } failure)
        {
            // For example a port that another program uses, or a certificate that cannot be read.
            throw failure;
        }
    }

    private int Listen()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            // The limit of gRPC applies to each message. A stream has no total size.
            options.Limits.MaxRequestBodySize = null;

            // A client that disappears without closing its connection would keep its streams and their handlers.
            options.Limits.Http2.KeepAlivePingDelay = TimeSpan.FromSeconds(30);
            options.Limits.Http2.KeepAlivePingTimeout = TimeSpan.FromSeconds(20);
            options.Listen(IPAddress.Parse(NormalizeHost(_host)), _requestedPort, listen =>
            {
                listen.Protocols = HttpProtocols.Http2;
                if (_tls is { } tls)
                {
                    listen.UseHttps(tls.Certificate, tls.Password, static https => https.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13);
                }
            });
        });
        builder.Services.AddGrpc(options =>
        {
            options.MaxReceiveMessageSize = _maximumMessageBytes;
            options.MaxSendMessageSize = _maximumMessageBytes;
        });
        builder.Services.AddSingleton(this);
        builder.Services.AddSingleton<VelaGrpcService>();
        builder.Services.AddSingleton<IServiceMethodProvider<VelaGrpcService>>(new GrpcMethodProvider(_methods.Values));

        var app = builder.Build();
        Stopping = app.Lifetime.ApplicationStopping;
        if (_methods.Count > 0)
        {
            app.MapGrpcService<VelaGrpcService>();
        }

        if (!_handlers.IsEmpty || _methods.Count == 0)
        {
            app.MapGrpcService<VelaRpcDispatcher>();
        }

        try
        {
            app.Start();
        }
        catch
        {
            app.DisposeAsync().AsTask().GetAwaiter().GetResult();
            throw;
        }

        _app = app;
        _port = app.Urls.Select(static url => new Uri(url).Port).FirstOrDefault();
        if (_port == 0 && _requestedPort > 0)
        {
            _port = _requestedPort;
        }

        return _port;
    }

    /// <summary>Runs until shutdown.</summary>
    public int Run()
    {
        Start();
        _app!.WaitForShutdown();
        return 0;
    }

    /// <summary>Stops the server.</summary>
    public void Stop()
    {
        if (_app is null)
        {
            return;
        }

        _app.StopAsync().GetAwaiter().GetResult();
        _app.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _app = null;
    }

    internal string Dispatch(string method, string body)
    {
        if (!_handlers.TryGetValue(method, out var handler))
        {
            throw new GrpcRejection(new Status(StatusCode.NotFound, $"Unknown method '{method}'."));
        }

        return handler(body ?? string.Empty) ?? string.Empty;
    }

    /// <summary>Runs the checks in order. The first error ends the call.</summary>
    internal async ValueTask CheckAsync(GrpcCall call)
    {
        foreach (var check in _checks)
        {
            if ((await check(call)).TryGetValue(out var error))
            {
                throw error.ToException();
            }
        }
    }

    internal void Report(string method, Exception exception)
    {
        try
        {
            _onError?.Invoke(method, exception.Message);
        }
        catch (Exception)
        {
            // A mistake while reporting an error must not change the response.
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
            _app = null;
        }
    }

    private void Add(GrpcMethod method)
    {
        BeforeStart();
        if (!_methods.TryAdd(method.FullName, method))
        {
            throw Mistake($"The method '{method.FullName}' already has a handler.");
        }
    }

    private void BeforeStart()
    {
        if (_app is not null)
        {
            throw Mistake("Configure the gRPC server before starting it.");
        }
    }

    private static string NormalizeHost(string host) =>
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ? "127.0.0.1" : host;
}

/// <summary>Generated-service dispatcher for <see cref="VelaRpc"/>.</summary>
public sealed class VelaRpcDispatcher : VelaRpc.VelaRpcBase
{
    private readonly GrpcServer _server;

    /// <summary>Creates the dispatcher.</summary>
    public VelaRpcDispatcher(GrpcServer server) => _server = server;

    /// <inheritdoc />
    public override async Task<RpcResponse> Call(RpcRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var call = new GrpcCall(context, request.Method, default);
        try
        {
            await _server.CheckAsync(call);
            return new RpcResponse { Body = _server.Dispatch(request.Method, request.Body), Status = 0 };
        }
        catch (Exception exception) when (exception is not GrpcRejection)
        {
            // Exception messages can expose file paths, SQL, and other internals; clients get a generic error.
            _server.Report(request.Method, exception);
            throw new RpcException(new Status(StatusCode.Internal, "The call could not be completed."));
        }
    }
}
