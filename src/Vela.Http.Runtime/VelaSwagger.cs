using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Vela.Http;

/// <summary>Swagger/OpenAPI support for <see cref="HttpServer"/>.</summary>
public sealed partial class HttpServer
{
    private static readonly string[] SwaggerPaths = ["/swagger", "/swagger/", "/swagger/index.html", "/swagger/v1/swagger.json"];
    private readonly ConcurrentDictionary<string, VelaSwaggerOperation> _routeDescriptions = new(StringComparer.Ordinal);
    private bool _swaggerEnabled;
    private string _swaggerTitle = "Vela API";
    private string _swaggerVersion = "v1";
    private string _swaggerDescription = string.Empty;

    /// <summary>Enables the offline Swagger UI at <c>/swagger</c> and OpenAPI JSON at <c>/swagger/v1/swagger.json</c>.</summary>
    /// <param name="title">The API title shown in the document and UI.</param>
    /// <param name="version">The API document version.</param>
    /// <param name="description">An optional API description.</param>
    public void UseSwagger(string title, string version, string description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ArgumentNullException.ThrowIfNull(description);
        if (_app is not null)
        {
            throw new InvalidOperationException("Swagger must be enabled before the HTTP server starts.");
        }

        foreach (var path in SwaggerPaths)
        {
            if (_routes.ContainsKey($"GET {path}"))
            {
                throw new InvalidOperationException($"Route 'GET {path}' conflicts with the reserved Swagger endpoint.");
            }
        }

        _swaggerTitle = title.Trim();
        _swaggerVersion = version.Trim();
        _swaggerDescription = description.Trim();
        _swaggerEnabled = true;
    }

    /// <summary>Adds or replaces OpenAPI metadata for one mapped route. It may be called before or after mapping.</summary>
    /// <param name="method">The HTTP method.</param>
    /// <param name="path">The exact route path.</param>
    /// <param name="summary">A short operation summary.</param>
    /// <param name="description">A longer operation description.</param>
    /// <param name="tag">The UI grouping tag.</param>
    /// <param name="requestExample">An example raw request body, usually JSON text.</param>
    /// <param name="responseExample">An example raw response body, usually JSON text.</param>
    /// <param name="requiresBearerAuthorization">Whether the operation requires the BearerAuth security scheme.</param>
    public void DescribeRoute(
        string method,
        string path,
        string summary,
        string description,
        string tag,
        string requestExample,
        string responseExample,
        bool requiresBearerAuthorization)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(summary);
        ArgumentNullException.ThrowIfNull(description);
        ArgumentNullException.ThrowIfNull(tag);
        ArgumentNullException.ThrowIfNull(requestExample);
        ArgumentNullException.ThrowIfNull(responseExample);
        if (!path.StartsWith('/'))
        {
            path = "/" + path;
        }

        var normalizedMethod = method.Trim().ToUpperInvariant();
        _routeDescriptions[RouteKey(normalizedMethod, path)] = new VelaSwaggerOperation(
            normalizedMethod,
            path,
            summary.Trim(),
            description.Trim(),
            string.IsNullOrWhiteSpace(tag) ? DefaultTag(path) : tag.Trim(),
            requestExample,
            responseExample,
            requiresBearerAuthorization);
    }

    /// <summary>Builds the current OpenAPI 3.0.3 JSON document from mapped routes and descriptions.</summary>
    /// <returns>A deterministic JSON document.</returns>
    public string BuildOpenApiDocument() => VelaSwagger.BuildDocument(
        _swaggerTitle,
        _swaggerVersion,
        _swaggerDescription,
        _routes.Keys,
        _routeDescriptions);

    internal void RegisterDefaultSwaggerDescription(string method, string path)
    {
        var normalizedMethod = method.ToUpperInvariant();
        var key = RouteKey(normalizedMethod, path);
        _ = _routeDescriptions.GetOrAdd(key, _ => VelaSwaggerOperation.Default(normalizedMethod, path));
    }

    internal void EnsureSwaggerRouteIsAvailable(string method, string path)
    {
        if (_swaggerEnabled
            && string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)
            && SwaggerPaths.Contains(path, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Route 'GET {path}' is reserved by Swagger.");
        }
    }

    internal void MapSwaggerEndpoints(WebApplication app)
    {
        if (!_swaggerEnabled)
        {
            return;
        }

        app.MapGet("/swagger/v1/swagger.json", (HttpResponse response) =>
        {
            response.Headers.CacheControl = "no-store";
            response.Headers["X-Content-Type-Options"] = "nosniff";
            return Results.Content(BuildOpenApiDocument(), "application/json", Encoding.UTF8);
        });
        app.MapGet("/swagger", (HttpResponse response) => SwaggerUi(response));
        app.MapGet("/swagger/index.html", (HttpResponse response) => SwaggerUi(response));
    }

    private static IResult SwaggerUi(HttpResponse response)
    {
        response.Headers.CacheControl = "no-store";
        response.Headers.ContentSecurityPolicy = "default-src 'self'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'; img-src 'self' data:; base-uri 'none'; frame-ancestors 'none'";
        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.Headers["Referrer-Policy"] = "no-referrer";
        return Results.Content(VelaSwagger.UiHtml, "text/html", Encoding.UTF8);
    }

    private static string RouteKey(string method, string path) => $"{method} {path}";

    private static string DefaultTag(string path)
    {
        var segment = path.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return string.IsNullOrWhiteSpace(segment) ? "Default" : char.ToUpperInvariant(segment[0]) + segment[1..];
    }
}

internal sealed record VelaSwaggerOperation(
    string Method,
    string Path,
    string Summary,
    string Description,
    string Tag,
    string RequestExample,
    string ResponseExample,
    bool RequiresBearerAuthorization)
{
    public static VelaSwaggerOperation Default(string method, string path) => new(
        method,
        path,
        $"{method} {path}",
        string.Empty,
        path.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() is { Length: > 0 } segment
            ? char.ToUpperInvariant(segment[0]) + segment[1..]
            : "Default",
        string.Empty,
        string.Empty,
        false);
}

internal static partial class VelaSwagger
{
    private static readonly string[] MethodOrder = ["get", "post", "put", "patch", "delete"];

    public static string BuildDocument(
        string title,
        string version,
        string description,
        IEnumerable<string> routeKeys,
        IReadOnlyDictionary<string, VelaSwaggerOperation> descriptions)
    {
        var operations = routeKeys
            .Select(key => descriptions.TryGetValue(key, out var operation) ? operation : ParseDefault(key))
            .Where(static operation => operation is not null)
            .Cast<VelaSwaggerOperation>()
            .Where(static operation => !operation.Path.StartsWith("/swagger", StringComparison.OrdinalIgnoreCase))
            .OrderBy(static operation => operation.Path, StringComparer.Ordinal)
            .ThenBy(static operation => Array.IndexOf(MethodOrder, operation.Method.ToLowerInvariant()))
            .ToArray();

        var info = new JsonObject
        {
            ["title"] = title,
            ["version"] = version,
        };
        if (!string.IsNullOrWhiteSpace(description))
        {
            info["description"] = description;
        }

        var paths = new JsonObject();
        foreach (var group in operations.GroupBy(static operation => operation.Path, StringComparer.Ordinal))
        {
            var pathItem = new JsonObject();
            foreach (var operation in group.OrderBy(static item => Array.IndexOf(MethodOrder, item.Method.ToLowerInvariant())))
            {
                pathItem[operation.Method.ToLowerInvariant()] = BuildOperation(operation);
            }

            paths[group.Key] = pathItem;
        }

        var tags = new JsonArray();
        foreach (var tag in operations.Select(static operation => operation.Tag).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            tags.Add(new JsonObject { ["name"] = tag });
        }

        var document = new JsonObject
        {
            ["openapi"] = "3.0.3",
            ["info"] = info,
            ["servers"] = new JsonArray { new JsonObject { ["url"] = "/" } },
            ["paths"] = paths,
            ["components"] = new JsonObject
            {
                ["securitySchemes"] = new JsonObject
                {
                    ["BearerAuth"] = new JsonObject
                    {
                        ["type"] = "http",
                        ["scheme"] = "bearer",
                        ["bearerFormat"] = "JWT",
                    },
                },
            },
        };
        if (tags.Count > 0)
        {
            document["tags"] = tags;
        }

        return document.ToJsonString();
    }

    private static VelaSwaggerOperation? ParseDefault(string key)
    {
        var separator = key.IndexOf(' ', StringComparison.Ordinal);
        return separator <= 0 ? null : VelaSwaggerOperation.Default(key[..separator], key[(separator + 1)..]);
    }

    private static JsonObject BuildOperation(VelaSwaggerOperation operation)
    {
        var result = new JsonObject
        {
            ["tags"] = new JsonArray { operation.Tag },
            ["summary"] = operation.Summary,
            ["operationId"] = OperationId(operation),
        };
        if (!string.IsNullOrWhiteSpace(operation.Description))
        {
            result["description"] = operation.Description;
        }

        if (operation.Method is "POST" or "PUT" or "PATCH")
        {
            result["requestBody"] = new JsonObject
            {
                ["required"] = false,
                ["content"] = JsonContent(operation.RequestExample),
            };
        }

        var responses = new JsonObject
        {
            ["200"] = new JsonObject
            {
                ["description"] = "Success",
                ["content"] = JsonContent(operation.ResponseExample),
            },
            ["500"] = ErrorResponse("Internal error"),
        };
        if (operation.RequiresBearerAuthorization)
        {
            responses["401"] = ErrorResponse("Unauthorized");
            result["security"] = new JsonArray { new JsonObject { ["BearerAuth"] = new JsonArray() } };
        }

        result["responses"] = responses;
        return result;
    }

    private static JsonObject JsonContent(string example)
    {
        var schema = new JsonObject { ["type"] = "string" };
        var media = new JsonObject { ["schema"] = schema };
        if (!string.IsNullOrEmpty(example))
        {
            media["example"] = example;
        }

        return new JsonObject { ["application/json"] = media };
    }

    private static JsonObject ErrorResponse(string description) => new()
    {
        ["description"] = description,
        ["content"] = new JsonObject
        {
            ["application/json"] = new JsonObject
            {
                ["schema"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject { ["error"] = new JsonObject { ["type"] = "string" } },
                },
            },
        },
    };

    private static string OperationId(VelaSwaggerOperation operation)
    {
        var builder = new StringBuilder(operation.Method.ToLowerInvariant());
        foreach (var segment in operation.Path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var clean = new string(segment.Where(static character => char.IsLetterOrDigit(character)).ToArray());
            if (clean.Length > 0)
            {
                builder.Append(char.ToUpperInvariant(clean[0])).Append(clean[1..]);
            }
        }

        return builder.Length == operation.Method.Length ? builder.Append("Root").ToString() : builder.ToString();
    }
}
