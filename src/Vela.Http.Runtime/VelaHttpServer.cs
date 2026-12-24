using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Security.Authentication;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using Vela.Runtime;

namespace Vela.Http;

/// <summary>Bounded Kestrel HTTP server for Vela REST and GraphQL hosting.</summary>
public sealed partial class HttpServer : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, TextRoute> _routes = new(StringComparer.Ordinal);
    private readonly List<(string Path, VelaGraphqlSchema Schema)> _graphqlMounts = [];
    private WebApplication? _app;
    private int _port;
    private readonly string _host;
    private readonly int _requestedPort;
    private int _maxBodyBytes = 1_048_576;

    // Where the program made its last call, which a mistake in the configuration names.
    private string? _location;

    /// <summary>A route whose handler receives the body, and the headers as lines <c>Name: Value</c> if it reads them.</summary>
    private readonly record struct TextRoute(string Path, Func<string, string, string> Handler, bool ReadsHeaders);

    internal HttpServer(string host, int port, string? sourceLocation = null)
    {
        _location = sourceLocation;
        RequireText(host, "address of the server");
        _host = host;
        _requestedPort = port;
    }

    /// <summary>Creates a server bound to <paramref name="host"/>:<paramref name="port"/> (0 = ephemeral).</summary>
    public static HttpServer Create(string host, int port, string? sourceLocation = null) => new(host, port, sourceLocation);

    /// <summary>Creates a server with another clock for its keys.</summary>
    internal static HttpServer Create(string host, int port, TimeProvider clock) => new(host, port) { Clock = clock };

    /// <summary>
    /// Remembers where the program configures the server. The generated code calls it before each operation, so a mistake
    /// names its line, and an operation that has none only writes one field.
    /// </summary>
    /// <param name="sourceLocation">The Vela source location as <c>file:line:column</c>.</param>
    public HttpServer At(string sourceLocation)
    {
        _location = sourceLocation;
        return this;
    }

    private VelaNetworkException Mistake(string message, Exception? reason = null) => new(message, _location, reason);

    private void RequireText(string? value, string name) => VelaNetworkFailure.RequireText(value, name, _location);

    /// <summary>Sets the maximum request body size in bytes.</summary>
    public void SetMaxBodyBytes(int maxBodyBytes) =>
        _maxBodyBytes = Math.Clamp(maxBodyBytes, 256, 64 * 1024 * 1024);

    /// <summary>Maps a route. Handler receives the request body (empty for GET/DELETE) and returns the response body.</summary>
    public void Map(string method, string path, Func<string, string> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        Map(method, path, (body, _) => handler(body), readsHeaders: false);
    }

    /// <summary>
    /// Maps a route whose handler also receives the request headers (one <c>Name: Value</c> pair per line),
    /// so it can check credentials such as <c>Authorization</c> before answering.
    /// </summary>
    public void Map(string method, string path, Func<string, string, string> handler) => Map(method, path, handler, readsHeaders: true);

    private void Map(string method, string path, Func<string, string, string> handler, bool readsHeaders)
    {
        RequireText(method, "method of the route");
        RequireText(path, "path of the route");
        ArgumentNullException.ThrowIfNull(handler);
        if (!path.StartsWith('/'))
        {
            path = "/" + path;
        }

        EnsureSwaggerRouteIsAvailable(method, path);
        var key = RouteKey(method.ToUpperInvariant(), path);
        if (_endpoints.ContainsKey(key))
        {
            throw Mistake($"The route '{key}' is already registered.");
        }

        _routes[key] = new TextRoute(path, handler, readsHeaders);
        RegisterDefaultSwaggerDescription(method, path);
    }

    /// <summary>Maps GET <paramref name="path"/> to a no-argument handler.</summary>
    public void Get(string path, Func<string> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        Map("GET", path, _ => handler());
    }

    /// <summary>Maps GET <paramref name="path"/> to a body-aware handler (body usually empty).</summary>
    public void Get(string path, Func<string, string> handler) => Map("GET", path, handler);

    /// <summary>Maps POST <paramref name="path"/>.</summary>
    public void Post(string path, Func<string, string> handler) => Map("POST", path, handler);

    /// <summary>Maps PUT <paramref name="path"/>.</summary>
    public void Put(string path, Func<string, string> handler) => Map("PUT", path, handler);

    /// <summary>Maps DELETE <paramref name="path"/>.</summary>
    public void Delete(string path, Func<string> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        Map("DELETE", path, _ => handler());
    }

    /// <summary>Maps DELETE <paramref name="path"/> with a body-aware handler.</summary>
    public void Delete(string path, Func<string, string> handler) => Map("DELETE", path, handler);

    /// <summary>Maps GET <paramref name="path"/> to a handler receiving the body and request headers.</summary>
    public void Get(string path, Func<string, string, string> handler) => Map("GET", path, handler);

    /// <summary>Maps POST <paramref name="path"/> to a handler receiving the body and request headers.</summary>
    public void Post(string path, Func<string, string, string> handler) => Map("POST", path, handler);

    /// <summary>Maps PUT <paramref name="path"/> to a handler receiving the body and request headers.</summary>
    public void Put(string path, Func<string, string, string> handler) => Map("PUT", path, handler);

    /// <summary>Maps DELETE <paramref name="path"/> to a handler receiving the body and request headers.</summary>
    public void Delete(string path, Func<string, string, string> handler) => Map("DELETE", path, handler);

    /// <summary>Mounts a GraphQL schema at <paramref name="path"/>.</summary>
    public void MountGraphql(string path, VelaGraphqlSchema schema)
    {
        RequireText(path, "path of the route");
        ArgumentNullException.ThrowIfNull(schema);
        if (!path.StartsWith('/'))
        {
            path = "/" + path;
        }

        _graphqlMounts.Add((path, schema));
    }

    /// <summary>Starts the server and returns the bound TCP port.</summary>
    public int Start()
    {
        if (_app is not null)
        {
            return _port;
        }

        if (_bearer is null && _endpoints.Values.Any(static handler => handler.Access is { NeedsUser: true }))
        {
            throw Mistake("A route with a role or a policy requires JWT authentication.");
        }

        try
        {
            foreach (var (_, schema) in _graphqlMounts)
            {
                // Reports a mistake in the schema when the program starts instead of in the first request.
                _ = schema.Model;
            }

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
        ConfigureServices(builder);
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Limits.MaxRequestBodySize = _maxBodyBytes;
            options.AddServerHeader = false;
            options.Listen(IPAddress.Parse(NormalizeHost(_host)), _requestedPort, listener =>
            {
                if (_tls is { } tls)
                {
                    // Windows still accepts TLS 1.0 and 1.1 when the program does not choose.
                    listener.UseHttps(tls.Certificate, tls.Password, static https => https.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13);
                }
            });
        });
        builder.Services.ConfigureHttpJsonOptions(_ => { });

        var app = builder.Build();
        ConfigurePipeline(app);
        foreach (var (path, schema) in _graphqlMounts)
        {
            var mountSchema = schema;
            RequestDelegate handler = _filters.Count == 0 ? context => Graphql.GraphqlEndpoint.HandleAsync(context, mountSchema)
                : context => FilterGraphqlAsync(context, mountSchema);
            app.MapMethods(path, ["GET", "POST"], handler);
        }

        MapSwaggerEndpoints(app);
        MapRequestHandlers(app);
        app.MapMethods("/{**path}", ["GET", "POST", "PUT", "DELETE", "PATCH"], AnswerAsync);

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
        _port = app.Urls
            .Select(static url => new Uri(url).Port)
            .FirstOrDefault();
        if (_port == 0 && _requestedPort > 0)
        {
            _port = _requestedPort;
        }

        return _port;
    }

    /// <summary>Answers a request whose route only receives texts, or that has no route.</summary>
    private async Task AnswerAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? "/";
        var hasRoute = TryFindRoute(context.Request.Method, path, out var route);
        if (!hasRoute && _filters.Count == 0)
        {
            await Write(context.Response, StatusCodes.Status404NotFound, NotFoundBody);
            return;
        }

        if (hasRoute && _logging)
        {
            context.Items[RouteItem] = route.Path;
        }

        try
        {
            if (await TryReadBodyAsync(context) is not { } body)
            {
                return;
            }

            // A filter compares the path that the program wrote.
            if (_filters.Count > 0 && await FilterAsync(context, new VelaHttpRequest(context.Request, body, hasRoute ? route.Path : path)) is { HasValue: true } filtered)
            {
                await Respond(context, filtered.Value);
                return;
            }

            await (hasRoute
                ? Write(context.Response, StatusCodes.Status200OK, route.Handler(body, route.ReadsHeaders ? FormatHeaders(context.Request) : "") ?? "")
                : Write(context.Response, StatusCodes.Status404NotFound, NotFoundBody));
        }
        catch when (hasRoute)
        {
            // Only a failure or a log needs the name of the route.
            context.Items[RouteItem] = route.Path;
            throw;
        }
    }

    private const string NotFoundBody = "{\"error\":\"not_found\"}";

    /// <summary>Finds a route by its method and its path, without the slashes at the end that the program did not write.</summary>
    private bool TryFindRoute(string method, string path, out TextRoute route)
    {
        // The key is only for the search, so it is not a new text for each request.
        Span<char> small = stackalloc char[256];
        var length = method.Length + 1 + path.Length;
        var key = length <= small.Length ? small[..length] : new char[length];
        var routes = _routes.GetAlternateLookup<ReadOnlySpan<char>>();
        method.AsSpan().ToUpperInvariant(key);
        key[method.Length] = ' ';
        path.CopyTo(key[(method.Length + 1)..]);
        if (routes.TryGetValue(key, out route))
        {
            return true;
        }

        var shorter = path.AsSpan().TrimEnd('/').Length;
        return shorter > 0 && shorter < path.Length && routes.TryGetValue(key[..(method.Length + 1 + shorter)], out route);
    }

    /// <summary>Runs until the process is stopped (blocking).</summary>
    public int Run()
    {
        Start();
        _app!.WaitForShutdown();
        return 0;
    }

    /// <summary>Stops the server if running.</summary>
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

    private static string FormatHeaders(HttpRequest request)
    {
        var builder = new StringBuilder(256);
        foreach (var (name, values) in request.Headers)
        {
            foreach (var value in values)
            {
                builder.Append(name).Append(": ").Append(value).Append('\n');
            }
        }

        return builder.ToString();
    }

    private static string NormalizeHost(string host) =>
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ? "127.0.0.1" : host;

    /// <summary>Reads the body of a request. When it is too large, answers with 413 and returns null.</summary>
    private ValueTask<string?> TryReadBodyAsync(HttpContext context) =>
        context.Request.ContentLength == 0 || context.Features.Get<IHttpRequestBodyDetectionFeature>() is { CanHaveBody: false }
            ? new ValueTask<string?>("")
            : TryReadBodyAsync(context, _maxBodyBytes);

    private static async ValueTask<string?> TryReadBodyAsync(HttpContext context, int maxBytes)
    {
        try
        {
            return await ReadBodyAsync(context.Request, maxBytes, context.RequestAborted);
        }
        catch (Exception error) when (error is InvalidOperationException or BadHttpRequestException { StatusCode: 413 })
        {
            await Write(context.Response, StatusCodes.Status413PayloadTooLarge, "{\"error\":\"payload_too_large\"}");
            return null;
        }
    }

    /// <summary>
    /// Writes a response with a body in the buffer of the connection. The server sends it when the request ends. The charset
    /// is always UTF-8, and without a media type the body is JSON.
    /// </summary>
    private static Task Write(HttpResponse response, int status, string body, string? type = null)
    {
        response.StatusCode = status;
        response.ContentType = type is null ? "application/json; charset=utf-8" : WithUtf8(type);
        response.ContentLength = Encoding.UTF8.GetByteCount(body);
        var start = response.StartAsync();
        if (!start.IsCompletedSuccessfully)
        {
            return WriteLaterAsync(start, response, body);
        }

        Encoding.UTF8.GetBytes(body, response.BodyWriter);
        return Task.CompletedTask;

        static async Task WriteLaterAsync(Task start, HttpResponse response, string body)
        {
            await start;
            Encoding.UTF8.GetBytes(body, response.BodyWriter);
        }
    }

    private static string WithUtf8(string type)
    {
        var value = MediaTypeHeaderValue.Parse(type);
        value.Encoding = Encoding.UTF8;
        return value.ToString();
    }

    private static async Task<string> ReadBodyAsync(HttpRequest request, int maxBytes, CancellationToken cancellationToken)
    {
        // The first buffer has the size that the client says, up to a page, so it cannot reserve memory that it does not send.
        var buffer = ArrayPool<byte>.Shared.Rent((int)Math.Min(request.ContentLength ?? 4096, 4096) + 1);
        try
        {
            var length = 0;
            int read;
            while ((read = await request.Body.ReadAsync(buffer.AsMemory(length), cancellationToken)) > 0)
            {
                length += read;
                if (length > maxBytes)
                {
                    throw new InvalidOperationException($"Request body exceeded {maxBytes} bytes.");
                }

                if (length == buffer.Length)
                {
                    var larger = ArrayPool<byte>.Shared.Rent(length * 2);
                    buffer.CopyTo(larger, 0);
                    ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
                    buffer = larger;
                }
            }

            var text = buffer.AsSpan(0, length);
            return Encoding.UTF8.GetString(text.StartsWith(Encoding.UTF8.Preamble) ? text[Encoding.UTF8.Preamble.Length..] : text);
        }
        finally
        {
            // A body can have a password, and the pool gives the buffer to other code.
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }
}

/// <summary>Static helpers emitted by the Vela HTTP core module.</summary>
public static class VelaHttp
{
    /// <summary>Creates an HTTP server.</summary>
    public static HttpServer CreateServer(string host, int port, string? sourceLocation = null) => HttpServer.Create(host, port, sourceLocation);

    /// <summary>Maps GET with a no-arg handler.</summary>
    public static void Get(HttpServer server, string path, Func<string> handler)
    {
        ArgumentNullException.ThrowIfNull(server);
        server.Get(path, handler);
    }

    /// <summary>Maps POST.</summary>
    public static void Post(HttpServer server, string path, Func<string, string> handler)
    {
        ArgumentNullException.ThrowIfNull(server);
        server.Post(path, handler);
    }

    /// <summary>Maps PUT.</summary>
    public static void Put(HttpServer server, string path, Func<string, string> handler)
    {
        ArgumentNullException.ThrowIfNull(server);
        server.Put(path, handler);
    }

    /// <summary>Maps DELETE with a no-arg handler.</summary>
    public static void Delete(HttpServer server, string path, Func<string> handler)
    {
        ArgumentNullException.ThrowIfNull(server);
        server.Delete(path, handler);
    }

    /// <summary>Maps GET with a handler receiving the body and request headers.</summary>
    public static void GetWithHeaders(HttpServer server, string path, Func<string, string, string> handler)
    {
        ArgumentNullException.ThrowIfNull(server);
        server.Get(path, handler);
    }

    /// <summary>Maps POST with a handler receiving the body and request headers.</summary>
    public static void PostWithHeaders(HttpServer server, string path, Func<string, string, string> handler)
    {
        ArgumentNullException.ThrowIfNull(server);
        server.Post(path, handler);
    }

    /// <summary>Maps PUT with a handler receiving the body and request headers.</summary>
    public static void PutWithHeaders(HttpServer server, string path, Func<string, string, string> handler)
    {
        ArgumentNullException.ThrowIfNull(server);
        server.Put(path, handler);
    }

    /// <summary>Maps DELETE with a handler receiving the body and request headers.</summary>
    public static void DeleteWithHeaders(HttpServer server, string path, Func<string, string, string> handler)
    {
        ArgumentNullException.ThrowIfNull(server);
        server.Delete(path, handler);
    }

    /// <summary>Enables Swagger UI and OpenAPI generation before startup.</summary>
    public static void UseSwagger(HttpServer server, string title, string version, string description)
    {
        ArgumentNullException.ThrowIfNull(server);
        server.UseSwagger(title, version, description);
    }

    /// <summary>Describes one route for OpenAPI generation.</summary>
    public static void DescribeRoute(
        HttpServer server,
        string method,
        string path,
        string summary,
        string description,
        string tag,
        string requestExample,
        string responseExample,
        bool requiresBearerAuthorization)
    {
        ArgumentNullException.ThrowIfNull(server);
        server.DescribeRoute(method, path, summary, description, tag, requestExample, responseExample, requiresBearerAuthorization);
    }

    /// <summary>Starts the server and returns the bound port.</summary>
    public static int Start(HttpServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        return server.Start();
    }

    /// <summary>Runs the server until shutdown.</summary>
    public static int Run(HttpServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        return server.Run();
    }

    /// <summary>Stops the server.</summary>
    public static void Stop(HttpServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        server.Stop();
    }

    /// <summary>Sets max request body bytes.</summary>
    public static void SetMaxBody(HttpServer server, int maxBodyBytes)
    {
        ArgumentNullException.ThrowIfNull(server);
        server.SetMaxBodyBytes(maxBodyBytes);
    }

    // A client for each request would leave one closed connection waiting in the system every time.
    private static readonly HttpClient LocalClient = new(new SocketsHttpHandler { UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(2) })
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    /// <summary>Performs a plaintext HTTP/1.1 GET and returns the response body (not headers).</summary>
    public static string ClientGet(string host, int port, string path, string? sourceLocation = null)
    {
        try
        {
            return LocalClient.GetStringAsync(Address(host, port, path, sourceLocation)).GetAwaiter().GetResult();
        }
        catch (Exception error) when (TranslateClient(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>Performs a plaintext HTTP/1.1 POST with a text body and returns the response body.</summary>
    public static string ClientPost(string host, int port, string path, string body, string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(body);
        try
        {
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = LocalClient.PostAsync(Address(host, port, path, sourceLocation), content).GetAwaiter().GetResult();
            return response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        }
        catch (Exception error) when (TranslateClient(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    private static string Address(string host, int port, string path, string? sourceLocation)
    {
        VelaNetworkFailure.RequireText(host, "address of the server", sourceLocation);
        VelaNetworkFailure.RequireText(path, "path", sourceLocation);
        return $"http://{host}:{port}{(path.StartsWith('/') ? "" : "/")}{path}";
    }

    // The program cannot cancel these requests, so a cancellation is always the time limit of the client.
    private static VelaRuntimeException? TranslateClient(Exception error, string? sourceLocation) => error is OperationCanceledException
        ? new VelaNetworkException("The server did not answer in 15 seconds.", sourceLocation, error)
        : VelaNetworkFailure.Translate(error, sourceLocation);
}
