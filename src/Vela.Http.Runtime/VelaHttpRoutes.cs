using System.Buffers;
using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features.Authentication;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;
using Vela.Runtime;

namespace Vela.Http;

/// <summary>Immutable request data. A handler can keep it after the HTTP context is recycled.</summary>
public sealed class VelaHttpRequest
{
    private readonly KeyValuePair<string, object?>[] _route;
    private readonly KeyValuePair<string, StringValues>[] _headers;
    private readonly string _queryText;
    private Dictionary<string, StringValues>? _query;
    private readonly ClaimsPrincipal? _user;
    private readonly CancellationToken _aborted;
    private VelaCancellation? _cancellation;
    private HttpBody _body;

    /// <summary>The request that handlers receive when no server is involved.</summary>
    internal static readonly VelaHttpRequest Empty = new();

    private VelaHttpRequest()
    {
        (Subject, Method, Path, _body) = ("", "", "", new HttpBody(""));
        _route = [];
        _headers = [];
        _queryText = "";
    }

    internal VelaHttpRequest(HttpRequest request, string body) : this(request, new HttpBody(body)) { }

    /// <param name="request">The request that arrived.</param>
    /// <param name="body">Its body.</param>
    /// <param name="path">The path that the program wrote, for a route without a pattern of its own.</param>
    internal VelaHttpRequest(HttpRequest request, HttpBody body, string? path = null)
    {
        // HttpContext.User creates a user when nobody has checked who it is.
        _user = request.HttpContext.Features.Get<IHttpAuthenticationFeature>()?.User;
        _aborted = request.HttpContext.RequestAborted;
        Subject = _user?.Identity?.Name ?? "";
        Method = request.Method;
        _body = body;
        if (path is not null)
        {
            Path = path;
            _route = [];
        }
        else
        {
            var received = request.Path.Value ?? "/";
            Path = request.HttpContext.GetEndpoint() is RouteEndpoint { RoutePattern.RawText: { } route } ? SpellAs(route, received) : received;
            _route = Copy(request.RouteValues);
        }

        _queryText = request.QueryString.Value ?? "";
        _headers = Copy(request.Headers);
    }

    // A request has few values, and a program reads one or two, so a search is cheaper than a table for each request.
    private static KeyValuePair<string, T>[] Copy<T>(ICollection<KeyValuePair<string, T>> values)
    {
        if (values.Count == 0)
        {
            return [];
        }

        var copy = new KeyValuePair<string, T>[values.Count];
        values.CopyTo(copy, 0);
        return copy;
    }

    private static T? Find<T>(KeyValuePair<string, T>[] values, string name)
    {
        foreach (var (key, value) in values)
        {
            if (key.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
        }

        return default;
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
    public string Body => _body.Text;
    /// <summary>Reads the request as a typed JSON value without an intermediate text.</summary>
    public Option<T> DeserializeJson<T, TFormat>() where TFormat : struct, IVelaJson<T> => _body.Deserialize<T, TFormat>();
    /// <summary>Reads the request with the field diagnostics of json.read or json.read_partial.</summary>
    public Result<T, string> ReadJson<T, TFormat>(bool isPartial) where TFormat : struct, IVelaJson<T> => _body.Read<T, TFormat>(isPartial);
    /// <summary>Gets a route segment or an empty string.</summary>
    public string Param(string name) => Convert.ToString(Find(_route, name), CultureInfo.InvariantCulture) ?? "";
    /// <summary>Gets a query value or an empty string.</summary>
    public string Query(string name) => _queryText.Length == 0 ? "" : (_query ??= QueryHelpers.ParseQuery(_queryText)).GetValueOrDefault(name).ToString();
    /// <summary>Gets a request header or an empty string.</summary>
    public string Header(string name) => Find(_headers, name).ToString();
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
    private const string Cookie = "Set-Cookie";

    // The characters of a name in RFC 9110, section 5.6.2.
    private static readonly SearchValues<char> NameCharacters =
        SearchValues.Create("!#$%&'*+-.^_`|~0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz");

    // The server writes them. A second value could make two programs read a different end of the message.
    private static readonly HashSet<string> ServerHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Connection", "Content-Length", "Keep-Alive", "Proxy-Connection", "TE", "Trailer", "Transfer-Encoding", "Upgrade"
    };

    /// <summary>Builds an HTTP response with a final status code.</summary>
    public static VelaHttpDetailedResponse Response(int status, string body, string? sourceLocation = null) =>
        Response(status, new HttpBody(body), sourceLocation);

    /// <summary>Builds a response from a typed value, serializing it before validating the status, just like the two calls in Vela.</summary>
    public static VelaHttpDetailedResponse ResponseJson<T, TFormat>(int status, T value, string? jsonLocation = null, string? sourceLocation = null)
        where TFormat : struct, IVelaJson<T> => Response(status, new HttpBody(VelaJson.SerializeUtf8<T, TFormat>(value, jsonLocation)), sourceLocation);

    private static VelaHttpDetailedResponse Response(int status, HttpBody body, string? sourceLocation) => status is >= 200 and <= 599
        ? new(status, body, "", "")
        : throw new VelaNetworkException($"The status of a response goes from 200 to 599, but received {status}.", sourceLocation);

    /// <summary>Builds a 201 response with a local resource location.</summary>
    public static VelaHttpDetailedResponse Created(string path, string body, string? sourceLocation = null) =>
        Created(path, new HttpBody(body), sourceLocation);

    /// <summary>Builds a 201 response from a typed value and a local resource location.</summary>
    public static VelaHttpDetailedResponse CreatedJson<T, TFormat>(string path, T value, string? jsonLocation = null, string? sourceLocation = null)
        where TFormat : struct, IVelaJson<T> => Created(path, new HttpBody(VelaJson.SerializeUtf8<T, TFormat>(value, jsonLocation)), sourceLocation);

    private static VelaHttpDetailedResponse Created(string path, HttpBody body, string? sourceLocation)
    {
        if (string.IsNullOrWhiteSpace(path) || !path.StartsWith('/') || path.StartsWith("//", StringComparison.Ordinal)
            || path.Contains('\\') || path.Any(static c => c <= ' ' || c >= 127))
        {
            throw new VelaNetworkException("Expected an encoded local resource path.", sourceLocation);
        }

        return new(201, body, $"Location: {path}", "") { Location = path };
    }

    /// <summary>
    /// Returns a copy of a response with one more header. It replaces a header with the same name, except <c>Set-Cookie</c>,
    /// because each cookie needs its own. The headers of a response from another server stay out of the copy, because they
    /// can have cookies or describe a different body.
    /// </summary>
    /// <param name="response">The response, which does not change.</param>
    /// <param name="name">The name of the header.</param>
    /// <param name="value">Visible ASCII characters and spaces. A line break would let its author add headers or a body.</param>
    /// <param name="sourceLocation">The Vela source location as <c>file:line:column</c>, when known.</param>
    public static VelaHttpDetailedResponse WithHeader(VelaHttpDetailedResponse response, string name, string value, string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (FindMistake(name, value) is { } mistake)
        {
            throw new VelaNetworkException(mistake, sourceLocation);
        }

        if (ServerHeaders.Contains(name))
        {
            throw new VelaNetworkException($"The server writes the header '{name}'.", sourceLocation);
        }

        return new VelaHttpDetailedResponse(response.StatusCode, response.Payload, With(response.IsOwn ? response.Headers : "", name, value), "")
        {
            Location = name.Equals("Location", StringComparison.OrdinalIgnoreCase) ? value : response.Location
        };
    }

    /// <summary>Explains why HTTP does not allow a header. The text can go to a log, so it does not repeat the value.</summary>
    internal static string? FindMistake(string? name, string? value)
    {
        if (string.IsNullOrEmpty(name) || name.AsSpan().ContainsAnyExcept(NameCharacters))
        {
            return "The name of a header can only have letters, digits and the symbols of HTTP.";
        }

        if (value is null || value.AsSpan().ContainsAnyExceptInRange(' ', '~'))
        {
            return $"The value of the header '{name}' can only have visible ASCII characters and spaces.";
        }

        return name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) && !MediaTypeHeaderValue.TryParse(value, out _)
            ? "The value of the header 'Content-Type' is not a media type, such as text/html."
            : null;
    }

    private static string With(string headers, string name, string value)
    {
        if (headers.Length == 0)
        {
            return $"{name}: {value}\n";
        }

        var isCookie = name.Equals(Cookie, StringComparison.OrdinalIgnoreCase);
        var result = new StringBuilder(headers.Length + name.Length + value.Length + 4);
        foreach (var line in headers.AsSpan().EnumerateLines())
        {
            if (!line.IsEmpty && (isCookie || !(line.StartsWith(name, StringComparison.OrdinalIgnoreCase) && line[name.Length..] is [':', ..])))
            {
                result.Append(line).Append('\n');
            }
        }

        return result.Append(name).Append(": ").Append(value).Append('\n').ToString();
    }

    /// <summary>Writes the headers that the program added.</summary>
    /// <returns>The type of the body, or null when the program did not choose it.</returns>
    internal static string? Send(string headers, IHeaderDictionary target)
    {
        string? type = null;
        foreach (var line in headers.AsSpan().EnumerateLines())
        {
            var colon = line.IndexOf(':');
            if (colon < 0)
            {
                continue;
            }

            var name = line[..colon];
            if (name.Equals("Location", StringComparison.OrdinalIgnoreCase))
            {
                // The response already has it as a text.
                continue;
            }

            var value = line[(colon + 2)..].ToString();
            if (name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                type = value;
            }
            else if (name.Equals(Cookie, StringComparison.OrdinalIgnoreCase))
            {
                target.Append(Cookie, value);
            }
            else
            {
                target[name.ToString()] = value;
            }
        }

        return type;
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
        RequireText(method, "method of the route");
        RequireText(path, "path of the route");
        var verb = method.ToUpperInvariant();
        if (_app is not null || verb is not ("GET" or "POST" or "PUT" or "PATCH" or "DELETE"))
        {
            throw Mistake("Register a supported HTTP method before starting the server.");
        }

        if (!path.StartsWith('/') || path.Contains("//", StringComparison.Ordinal) || path.Contains('?') || path.Contains('#'))
        {
            throw Mistake("Expected an absolute route path without query or fragment.");
        }

        EnsureSwaggerRouteIsAvailable(verb, path);
        var pattern = Parse(path);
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
                throw Mistake("Each segment must be a literal or a required {name} parameter.");
            }
        }

        var key = RouteKey(verb, path);
        if (_routes.ContainsKey(key) || !_patterns.Add(shape.ToString()))
        {
            throw Mistake($"The route pattern '{key}' is already registered.");
        }

        _endpoints.Add(key, handler);
        RegisterDefaultSwaggerDescription(verb, path);
    }

    private RoutePattern Parse(string path)
    {
        try
        {
            return RoutePatternFactory.Parse(path);
        }
        catch (RoutePatternException error)
        {
            throw Mistake(error.Message, error);
        }
    }

    private void MapRequestHandlers(WebApplication app)
    {
        foreach (var (key, handler) in _endpoints)
        {
            var split = key.IndexOf(' ');
            var endpoint = app.MapMethods(key[(split + 1)..], [key[..split]], context => InvokeAsync(context, handler));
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

    private async Task InvokeAsync(HttpContext context, Handler handler)
    {
        if (await TryReadBodyAsync(context, keepUtf8: true) is not { } body)
        {
            return;
        }

        var request = new VelaHttpRequest(context.Request, body);
        if (_filters.Count > 0 && await FilterAsync(context, request) is { HasValue: true } filtered)
        {
            await Respond(context, filtered.Value);
        }
        else if (handler.Access is { Policies.Length: > 0 } access && !await AcceptsAsync(access, request))
        {
            await Write(context.Response, StatusCodes.Status403Forbidden, "{\"error\":\"forbidden\"}");
        }
        else
        {
            await Respond(context, await handler.Invoke(request));
        }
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

    /// <summary>Adds the filters to an endpoint of the server itself, such as the documentation or a WebSocket.</summary>
    private RequestDelegate Filtered(RequestDelegate next) => _filters.Count == 0 ? next : async context =>
    {
        // These endpoints do not read a body.
        var filtered = await FilterAsync(context, new VelaHttpRequest(context.Request, ""));
        await (filtered.HasValue ? Respond(context, filtered.Value) : next(context));
    };

    private static Task Respond(HttpContext context, VelaHttpDetailedResponse result)
    {
        var response = context.Response;
        if (result.Location is not null)
        {
            response.Headers.Location = result.Location;
        }

        var type = result.IsOwn && result.Headers.Length != 0 ? VelaHttpResults.Send(result.Headers, response.Headers) : null;
        if (result.StatusCode is 204 or 205 or 304)
        {
            response.StatusCode = result.StatusCode;
            return Task.CompletedTask;
        }

        return Write(response, result.StatusCode, result.Payload, type);
    }

    /// <summary>Gives the filters the same request that a typed route has, and then runs the operation.</summary>
    private async Task FilterGraphqlAsync(HttpContext context, VelaGraphqlSchema schema)
    {
        if (await TryReadBodyAsync(context) is not { } body)
        {
            return;
        }

        var filtered = await FilterAsync(context, new VelaHttpRequest(context.Request, body));
        if (filtered.HasValue)
        {
            await Respond(context, filtered.Value);
            return;
        }

        await Graphql.GraphqlEndpoint.HandleAsync(context, schema, body.Text);
    }
}
