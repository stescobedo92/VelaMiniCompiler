using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Vela.Http;

/// <summary>Bounded Kestrel HTTP server for Vela REST and GraphQL hosting.</summary>
public sealed partial class HttpServer : IAsyncDisposable
{
    // Handlers receive (body, request headers as "Name: Value" lines) so routes can authenticate callers.
    private readonly ConcurrentDictionary<string, Func<string, string, string>> _routes = new(StringComparer.Ordinal);
    private readonly List<(string Path, VelaGraphqlSchema Schema)> _graphqlMounts = [];
    private WebApplication? _app;
    private int _port;
    private readonly string _host;
    private readonly int _requestedPort;
    private int _maxBodyBytes = 1_048_576;

    internal HttpServer(string host, int port)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        _host = host;
        _requestedPort = port;
    }

    /// <summary>Creates a server bound to <paramref name="host"/>:<paramref name="port"/> (0 = ephemeral).</summary>
    public static HttpServer Create(string host, int port) => new(host, port);

    /// <summary>Creates a server with another clock for its keys.</summary>
    internal static HttpServer Create(string host, int port, TimeProvider clock) => new(host, port) { Clock = clock };

    /// <summary>Sets the maximum request body size in bytes.</summary>
    public void SetMaxBodyBytes(int maxBodyBytes) =>
        _maxBodyBytes = Math.Clamp(maxBodyBytes, 256, 64 * 1024 * 1024);

    /// <summary>Maps a route. Handler receives the request body (empty for GET/DELETE) and returns the response body.</summary>
    public void Map(string method, string path, Func<string, string> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        Map(method, path, (body, _) => handler(body));
    }

    /// <summary>
    /// Maps a route whose handler also receives the request headers (one <c>Name: Value</c> pair per line),
    /// so it can check credentials such as <c>Authorization</c> before answering.
    /// </summary>
    public void Map(string method, string path, Func<string, string, string> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(handler);
        if (!path.StartsWith('/'))
        {
            path = "/" + path;
        }

        EnsureSwaggerRouteIsAvailable(method, path);
        var key = RouteKey(method.ToUpperInvariant(), path);
        if (_endpoints.ContainsKey(key))
        {
            throw new ArgumentException("The route is already registered.", nameof(path));
        }

        _routes[key] = handler;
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
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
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
            throw new InvalidOperationException("A route with a role or a policy requires JWT authentication.");
        }

        foreach (var (_, schema) in _graphqlMounts)
        {
            // Reports a mistake in the schema when the program starts instead of in the first request.
            _ = schema.Model;
        }

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        ConfigureServices(builder);
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Limits.MaxRequestBodySize = _maxBodyBytes;
            options.Listen(IPAddress.Parse(NormalizeHost(_host)), _requestedPort, listener =>
            {
                if (_tls is { } tls)
                {
                    listener.UseHttps(tls.Certificate, tls.Password);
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
        app.MapMethods("/{**path}", ["GET", "POST", "PUT", "DELETE", "PATCH"], AsRequestDelegate(async context =>
        {
            var request = context.Request;
            var key = $"{request.Method.ToUpperInvariant()} {request.Path.Value ?? "/"}";
            if (!_routes.TryGetValue(key, out var handler))
            {
                // Also try without trailing slash normalization
                if (key.EndsWith('/') && key.Length > ("GET /").Length)
                {
                    _routes.TryGetValue(key.TrimEnd('/'), out handler);
                }
            }

            if (handler is null)
            {
                return Results.Content("{\"error\":\"not_found\"}", "application/json", statusCode: 404);
            }

            string body;
            try
            {
                body = await ReadBodyAsync(request, _maxBodyBytes, context.RequestAborted);
            }
            catch (Exception error) when (error is InvalidOperationException or BadHttpRequestException { StatusCode: 413 })
            {
                return Results.Content("{\"error\":\"payload_too_large\"}", "application/json", statusCode: StatusCodes.Status413PayloadTooLarge);
            }

            string responseBody;
            try
            {
                responseBody = handler(body, FormatHeaders(request));
            }
            catch (Exception)
            {
                // Exception messages can expose file paths, SQL, and other internals; clients get a generic error.
                return Results.Content("{\"error\":\"internal_error\"}", "application/json", statusCode: StatusCodes.Status500InternalServerError);
            }

            return Results.Content(responseBody ?? string.Empty, "application/json", Encoding.UTF8);
        }));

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

    // Route patterns are provided by Vela at runtime. Binding HttpContext directly avoids
    // RequestDelegateFactory reflection and keeps results explicit in Native AOT binaries.
    private static RequestDelegate AsRequestDelegate(Func<HttpContext, Task<IResult>> handler) =>
        async context =>
        {
            var result = await handler(context);
            await result.ExecuteAsync(context);
        };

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
        var builder = new StringBuilder();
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

    private static async Task<string> ReadBodyAsync(HttpRequest request, int maxBytes, CancellationToken cancellationToken)
    {
        if (request.ContentLength == 0 || request.HttpContext.Features.Get<IHttpRequestBodyDetectionFeature>() is { CanHaveBody: false })
        {
            return string.Empty;
        }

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
    public static HttpServer CreateServer(string host, int port) => HttpServer.Create(host, port);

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

    /// <summary>Performs a plaintext HTTP/1.1 GET and returns the response body (not headers).</summary>
    public static string ClientGet(string host, int port, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!path.StartsWith('/'))
        {
            path = "/" + path;
        }

        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        var url = $"http://{host}:{port}{path}";
        return client.GetStringAsync(url).GetAwaiter().GetResult();
    }

    /// <summary>Performs a plaintext HTTP/1.1 POST with a text body and returns the response body.</summary>
    public static string ClientPost(string host, int port, string path, string body)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(body);
        if (!path.StartsWith('/'))
        {
            path = "/" + path;
        }

        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        var url = $"http://{host}:{port}{path}";
        using var response = client.PostAsync(url, content).GetAwaiter().GetResult();
        return response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
    }
}
