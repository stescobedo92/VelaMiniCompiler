using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Vela.Runtime;

namespace Vela.Http;

/// <summary>Immutable request data. A handler can keep it after the HTTP context is recycled.</summary>
public sealed class VelaHttpRequest
{
    private readonly Dictionary<string, string> _route;
    private readonly Dictionary<string, string> _query;
    private readonly Dictionary<string, string> _headers;
    private readonly ClaimsPrincipal? _user;
    private readonly CancellationToken _aborted;
    private VelaCancellation? _cancellation;

    /// <summary>The request that handlers receive when no server is involved.</summary>
    internal static readonly VelaHttpRequest Empty = new();

    private VelaHttpRequest()
    {
        (Subject, Method, Path, Body) = ("", "", "", "");
        _route = _query = _headers = [];
    }

    internal VelaHttpRequest(HttpRequest request, string body)
    {
        _user = request.HttpContext.User;
        _aborted = request.HttpContext.RequestAborted;
        Subject = _user.Identity?.Name ?? "";
        Method = request.Method;
        var path = request.Path.Value ?? "/";
        Path = request.HttpContext.GetEndpoint() is RouteEndpoint { RoutePattern.RawText: { } route } ? SpellAs(route, path) : path;
        Body = body;
        _route = request.RouteValues.ToDictionary(static p => p.Key,
            static p => Convert.ToString(p.Value, CultureInfo.InvariantCulture) ?? "", StringComparer.OrdinalIgnoreCase);
        _query = request.Query.ToDictionary(static p => p.Key, static p => p.Value.ToString(), StringComparer.OrdinalIgnoreCase);
        _headers = request.Headers.ToDictionary(static p => p.Key, static p => p.Value.ToString(), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Writes a path as the program wrote its route. ASP.NET Core ignores case and a final slash, so a filter that compares
    /// the received text would miss <c>/ADMIN/</c>, and the route would still answer.
    /// </summary>
    private static string SpellAs(string route, string path)
    {
        if (!route.Contains('{', StringComparison.Ordinal))
        {
            return route;
        }

        var template = route.AsSpan(1);
        var received = path.AsSpan(1);
        var result = new StringBuilder(path.Length);
        foreach (var range in template.Split('/'))
        {
            var end = received.IndexOf('/');
            var segment = end < 0 ? received : received[..end];
            received = end < 0 ? default : received[(end + 1)..];
            result.Append('/').Append(template[range] is ['{', ..] ? segment : template[range]);
        }

        return result.ToString();
    }

    /// <summary>Verified subject of the bearer token, empty for anonymous requests.</summary>
    public string Subject { get; }
    /// <summary>Gets a handle that is cancelled when the client leaves, so that the program does not finish work that nobody reads.</summary>
    public VelaCancellation Cancellation => _cancellation ??= VelaCancellation.Link(_aborted);
    /// <summary>Gets a value of the token, or an empty string.</summary>
    public string Claim(string name) => _user?.FindFirst(name)?.Value ?? "";
    /// <summary>Gets whether the token gives a role to the user.</summary>
    public bool HasRole(string role) => _user?.IsInRole(role) == true;
    /// <summary>Gets the HTTP verb.</summary>
    public string Method { get; }
    /// <summary>Gets the request path without its query string.</summary>
    public string Path { get; }
    /// <summary>Gets the bounded UTF-8 request body.</summary>
    public string Body { get; }
    /// <summary>Gets a route segment or an empty string.</summary>
    public string Param(string name) => _route.GetValueOrDefault(name, "");
    /// <summary>Gets a query value or an empty string.</summary>
    public string Query(string name) => _query.GetValueOrDefault(name, "");
    /// <summary>Gets a request header or an empty string.</summary>
    public string Header(string name) => _headers.GetValueOrDefault(name, "");
    /// <summary>Parses one integer query value without throwing on invalid or repeated values.</summary>
    public Option<int> QueryInt(string name) => Integer(Query(name));
    /// <summary>Parses one integer route segment.</summary>
    public Option<int> ParamInt(string name) => Integer(Param(name));

    private static Option<int> Integer(string text) =>
        int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)
            ? Option.Some(value) : Option.None<int>();
}

/// <summary>Builds explicit JSON responses for Vela routes.</summary>
public static class VelaHttpResults
{
    /// <summary>Builds an HTTP response with a final status code.</summary>
    public static VelaHttpDetailedResponse Response(int status, string body)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(status, 200);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(status, 599);
        return new(status, body, "", "");
    }

    /// <summary>Builds a 201 response with a local resource location.</summary>
    public static VelaHttpDetailedResponse Created(string path, string body)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!path.StartsWith('/') || path.StartsWith("//", StringComparison.Ordinal)
            || path.Contains('\\') || path.Any(static c => c <= ' ' || c >= 127))
        {
            throw new ArgumentException("Expected an encoded local resource path.", nameof(path));
        }

        return new(201, body, $"Location: {path}", "") { Location = path };
    }
}

public sealed partial class HttpServer
{
    private sealed record Handler(Func<VelaHttpRequest, ValueTask<VelaHttpDetailedResponse>> Invoke, VelaRouteAccess? Access);
    private readonly Dictionary<string, Handler> _endpoints = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _patterns = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Maps a request handler with explicit response status and required path parameters.</summary>
    public void Route(string method, string path, Func<VelaHttpRequest, VelaHttpDetailedResponse> handler, VelaRouteAccess? access = null)
    {
        ArgumentNullException.ThrowIfNull(handler);
        Register(method, path, new(request => ValueTask.FromResult(handler(request)), access));
    }

    /// <summary>Maps a task-returning route without blocking a worker thread.</summary>
    public void RouteAsync(string method, string path, Func<VelaHttpRequest, Task<VelaHttpDetailedResponse>> handler, VelaRouteAccess? access = null)
    {
        ArgumentNullException.ThrowIfNull(handler);
        Register(method, path, new(request => new ValueTask<VelaHttpDetailedResponse>(handler(request)), access));
    }

    private void Register(string method, string path, Handler handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var verb = method.ToUpperInvariant();
        if (_app is not null || verb is not ("GET" or "POST" or "PUT" or "PATCH" or "DELETE"))
        {
            throw new InvalidOperationException("Register a supported HTTP method before starting the server.");
        }

        if (!path.StartsWith('/') || path.Contains("//", StringComparison.Ordinal) || path.Contains('?') || path.Contains('#'))
        {
            throw new ArgumentException("Expected an absolute route path without query or fragment.", nameof(path));
        }

        EnsureSwaggerRouteIsAvailable(verb, path);
        var pattern = RoutePatternFactory.Parse(path);
        var shape = new StringBuilder(verb);
        foreach (var segment in pattern.PathSegments)
        {
            shape.Append('/');
            if (segment.Parts is [RoutePatternLiteralPart literal] && literal.Content.IndexOfAny(['{', '}']) < 0)
            {
                shape.Append(literal.Content);
            }
            else if (segment.Parts is [RoutePatternParameterPart { IsOptional: false, IsCatchAll: false, Default: null } parameter]
                && parameter.ParameterPolicies.Count == 0)
            {
                shape.Append("{}");
            }
            else
            {
                throw new ArgumentException("Each segment must be a literal or a required {name} parameter.", nameof(path));
            }
        }

        var key = RouteKey(verb, path);
        if (_routes.ContainsKey(key) || !_patterns.Add(shape.ToString()))
        {
            throw new ArgumentException("The route pattern is already registered.", nameof(path));
        }

        _endpoints.Add(key, handler);
        RegisterDefaultSwaggerDescription(verb, path);
    }

    private void MapRequestHandlers(WebApplication app)
    {
        foreach (var (key, handler) in _endpoints)
        {
            var split = key.IndexOf(' ');
            var endpoint = app.MapMethods(key[(split + 1)..], [key[..split]], AsRequestDelegate(async context =>
            {
                string body;
                try
                {
                    body = await ReadBodyAsync(context.Request, _maxBodyBytes, context.RequestAborted);
                }
                catch (Exception error) when (error is InvalidOperationException or BadHttpRequestException { StatusCode: 413 })
                {
                    return Results.Content("{\"error\":\"payload_too_large\"}", "application/json", statusCode: 413);
                }

                try
                {
                    var request = new VelaHttpRequest(context.Request, body);
                    var filtered = await FilterAsync(context, request);
                    return filtered.HasValue ? Respond(context, filtered.Value)
                        : handler.Access is { Policies.Length: > 0 } access && !await AcceptsAsync(access, request)
                            ? Results.Content("{\"error\":\"forbidden\"}", "application/json", statusCode: 403)
                            : Respond(context, await handler.Invoke(request));
                }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception)
                {
                    return Results.Content("{\"error\":\"internal_error\"}", "application/json", statusCode: 500);
                }
            }));
            if (handler.Access is { Role: { } role })
            {
                endpoint.RequireAuthorization(policy => policy.RequireAuthenticatedUser().RequireRole(role));
            }
            else if (handler.Access is { IsAnonymous: true })
            {
                endpoint.AllowAnonymous();
            }
        }
    }

    private static async ValueTask<bool> AcceptsAsync(VelaRouteAccess access, VelaHttpRequest request)
    {
        foreach (var policy in access.Policies)
        {
            if (!await policy(request))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Runs the filters in order, and returns the first response.</summary>
    private async ValueTask<Option<VelaHttpDetailedResponse>> FilterAsync(HttpContext context, VelaHttpRequest request)
    {
        var filtered = default(Option<VelaHttpDetailedResponse>);
        foreach (var filter in _filters)
        {
            context.RequestAborted.ThrowIfCancellationRequested();
            filtered = await filter(request);
            if (filtered.HasValue)
            {
                break;
            }
        }

        context.RequestAborted.ThrowIfCancellationRequested();
        return filtered;
    }

    private static IResult Respond(HttpContext context, VelaHttpDetailedResponse result)
    {
        if (result.Location is not null)
        {
            context.Response.Headers.Location = result.Location;
        }

        return result.StatusCode is 204 or 205 or 304
            ? Results.StatusCode(result.StatusCode)
            : Results.Content(result.Body, "application/json", Encoding.UTF8, result.StatusCode);
    }

    /// <summary>Gives the filters the same request that a typed route has, and then runs the operation.</summary>
    private async Task FilterGraphqlAsync(HttpContext context, VelaGraphqlSchema schema)
    {
        string body;
        try
        {
            body = await ReadBodyAsync(context.Request, _maxBodyBytes, context.RequestAborted);
        }
        catch (Exception error) when (error is InvalidOperationException or BadHttpRequestException { StatusCode: 413 })
        {
            await Results.Content("{\"error\":\"payload_too_large\"}", "application/json", statusCode: 413).ExecuteAsync(context);
            return;
        }

        var filtered = await FilterAsync(context, new VelaHttpRequest(context.Request, body));
        if (filtered.HasValue)
        {
            await Respond(context, filtered.Value).ExecuteAsync(context);
            return;
        }

        await Graphql.GraphqlEndpoint.HandleAsync(context, schema, body);
    }
}
