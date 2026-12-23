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
    private readonly Dictionary<string, VelaHttpContract> _contracts = new(StringComparer.Ordinal);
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
        RequireText(title, "title of the API");
        RequireText(version, "version of the API");
        ArgumentNullException.ThrowIfNull(description);
        if (_app is not null)
        {
            throw Mistake("Swagger must be enabled before the HTTP server starts.");
        }

        foreach (var path in SwaggerPaths)
        {
            if (_routes.ContainsKey($"GET {path}") || _endpoints.ContainsKey($"GET {path}"))
            {
                throw Mistake($"Route 'GET {path}' conflicts with the reserved Swagger endpoint.");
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
        RequireText(method, "method of the route");
        RequireText(path, "path of the route");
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

    /// <summary>Associates compiler-generated record schemas and an expected success status with a route.</summary>
    public void Contract(string method, string path, int status, string? requestSchema, string responseSchema)
    {
        RequireText(method, "method of the route");
        RequireText(path, "path of the route");
        ArgumentException.ThrowIfNullOrWhiteSpace(responseSchema);
        if (status is < 200 or > 299)
        {
            throw Mistake($"The status of a contract goes from 200 to 299, but received {status}.");
        }

        var key = RouteKey(method.ToUpperInvariant(), path);
        if (!_endpoints.ContainsKey(key) || _app is not null || !_routeDescriptions.ContainsKey(key))
        {
            throw Mistake("Describe the exact route after registration and before starting the server.");
        }

        _contracts[key] = new VelaHttpContract(status, requestSchema, responseSchema);
    }

    /// <summary>Documents an optional integer query parameter. The handler must validate its range.</summary>
    public void DescribeQueryInt(string method, string path, string name, int minimum, int maximum, int defaultValue)
    {
        if (defaultValue < minimum || defaultValue > maximum)
        {
            throw Mistake($"The default value {defaultValue} is not between {minimum} and {maximum}.");
        }

        AddQuery(method, path, name, new VelaQueryParameter("integer", "int32", "", false, (minimum, maximum, defaultValue)));
    }

    /// <summary>Documents a query parameter of any scalar type. The handler must check that it arrives and that it is valid.</summary>
    /// <param name="method">The HTTP method of a route that has a contract.</param>
    /// <param name="path">The exact path of the route.</param>
    /// <param name="name">The name of the parameter.</param>
    /// <param name="description">What the parameter does. It can be empty.</param>
    /// <param name="isRequired">Whether the route needs the parameter.</param>
    /// <param name="type">The type in OpenAPI, such as <c>string</c>.</param>
    /// <param name="format">The format in OpenAPI, such as <c>date</c>, or an empty text.</param>
    public void DescribeQuery(string method, string path, string name, string description, bool isRequired, string type, string format)
    {
        ArgumentNullException.ThrowIfNull(description);
        AddQuery(method, path, name, new VelaQueryParameter(type, format, description.Trim(), isRequired, null));
    }

    private void AddQuery(string method, string path, string name, VelaQueryParameter parameter)
    {
        RequireText(method, "method of the route");
        RequireText(name, "name of the query parameter");
        if (_app is not null || !_contracts.TryGetValue(RouteKey(method.ToUpperInvariant(), path), out var contract))
        {
            throw Mistake("Register a contract before documenting query parameters.");
        }

        contract.Query[name] = parameter;
    }

    /// <summary>Builds the current OpenAPI 3.0.3 JSON document from mapped routes and descriptions.</summary>
    /// <returns>A deterministic JSON document.</returns>
    public string BuildOpenApiDocument() => VelaSwagger.BuildDocument(
        _swaggerTitle,
        _swaggerVersion,
        _swaggerDescription,
        _routes.Keys.Concat(_endpoints.Keys),
        _routeDescriptions,
        _contracts);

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
            throw Mistake($"Route 'GET {path}' is reserved by Swagger.");
        }
    }

    internal void MapSwaggerEndpoints(WebApplication app)
    {
        if (!_swaggerEnabled)
        {
            return;
        }

        app.MapGet("/swagger/v1/swagger.json", Filtered(context =>
        {
            var response = context.Response;
            response.Headers.CacheControl = "no-store";
            response.Headers["X-Content-Type-Options"] = "nosniff";
            return Results.Content(BuildOpenApiDocument(), "application/json", Encoding.UTF8).ExecuteAsync(context);
        }));
        app.MapGet("/swagger", Filtered(static context => SwaggerUi(context.Response).ExecuteAsync(context)));
        app.MapGet("/swagger/index.html", Filtered(static context => SwaggerUi(context.Response).ExecuteAsync(context)));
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

internal sealed record VelaHttpContract(int Status, string? Request, string Response)
{
    public SortedDictionary<string, VelaQueryParameter> Query { get; } = new(StringComparer.Ordinal);
}

internal sealed record VelaQueryParameter(
    string Type, string Format, string Description, bool IsRequired, (int Minimum, int Maximum, int Default)? Limits)
{
    public JsonObject ToJson(string name)
    {
        var schema = new JsonObject { ["type"] = Type };
        if (Format.Length > 0)
        {
            schema["format"] = Format;
        }

        if (Limits is var (minimum, maximum, value))
        {
            (schema["minimum"], schema["maximum"], schema["default"]) = (minimum, maximum, value);
        }

        var parameter = new JsonObject { ["name"] = name, ["in"] = "query", ["required"] = IsRequired, ["schema"] = schema };
        if (Description.Length > 0)
        {
            parameter["description"] = Description;
        }

        return parameter;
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
        IReadOnlyDictionary<string, VelaSwaggerOperation> descriptions,
        IReadOnlyDictionary<string, VelaHttpContract> contracts)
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
                pathItem[operation.Method.ToLowerInvariant()] = BuildOperation(operation, contracts.GetValueOrDefault($"{operation.Method} {operation.Path}"));
            }

            paths[group.Key] = pathItem;
        }

        var tags = new JsonArray();
        foreach (var tag in operations.Select(static operation => operation.Tag).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            tags.Add((JsonNode)new JsonObject { ["name"] = tag });
        }

        var document = new JsonObject
        {
            ["openapi"] = "3.0.3",
            ["info"] = info,
            ["servers"] = new JsonArray(new JsonObject { ["url"] = "/" }),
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

    private static JsonObject BuildOperation(VelaSwaggerOperation operation, VelaHttpContract? contract)
    {
        var result = new JsonObject
        {
            ["tags"] = new JsonArray(JsonValue.Create(operation.Tag)),
            ["summary"] = operation.Summary,
            ["operationId"] = OperationId(operation),
        };
        if (!string.IsNullOrWhiteSpace(operation.Description))
        {
            result["description"] = operation.Description;
        }

        var parameters = new JsonArray();
        foreach (var segment in operation.Path.Split('/'))
        {
            if (segment.StartsWith('{') && segment.EndsWith('}') && segment.Length > 2)
            {
                parameters.Add((JsonNode)new JsonObject
                {
                    ["name"] = segment[1..^1], ["in"] = "path", ["required"] = true,
                    ["schema"] = new JsonObject { ["type"] = "string" }
                });
            }
        }

        var hasPath = parameters.Count != 0;
        if (contract is not null)
        {
            foreach (var (name, parameter) in contract.Query)
            {
                parameters.Add((JsonNode)parameter.ToJson(name));
            }
        }

        if (parameters.Count > 0)
        {
            result["parameters"] = parameters;
        }

        if (operation.Method is "POST" or "PUT" or "PATCH")
        {
            result["requestBody"] = new JsonObject
            {
                ["required"] = false,
                ["content"] = JsonContent(operation.RequestExample, contract?.Request),
            };
        }

        var status = contract?.Status ?? 200;
        var success = new JsonObject { ["description"] = status == 201 ? "Created" : "Success" };
        if (status is not (204 or 205))
        {
            success["content"] = JsonContent(operation.ResponseExample, contract?.Response);
        }

        if (status == 201)
        {
            success["headers"] = new JsonObject
            {
                ["Location"] = new JsonObject { ["schema"] = new JsonObject { ["type"] = "string" } }
            };
        }

        var responses = new JsonObject
        {
            [status.ToString(System.Globalization.CultureInfo.InvariantCulture)] = success,
            ["500"] = ErrorResponse("Internal error"),
        };
        if (contract is not null)
        {
            responses["400"] = ErrorResponse("Bad request");
            if (contract.Request is not null)
            {
                responses["413"] = ErrorResponse("Payload too large");
                responses["415"] = ErrorResponse("Unsupported media type");
            }

            if (hasPath)
            {
                responses["404"] = ErrorResponse("Not found");
            }
        }
        if (operation.RequiresBearerAuthorization)
        {
            responses["401"] = ErrorResponse("Unauthorized");
            result["security"] = new JsonArray(new JsonObject { ["BearerAuth"] = new JsonArray() });
        }

        result["responses"] = responses;
        return result;
    }

    private static JsonObject JsonContent(string example, string? contract)
    {
        var schema = contract is null ? new JsonObject { ["type"] = "string" } : JsonNode.Parse(contract);
        var media = new JsonObject { ["schema"] = schema };
        if (!string.IsNullOrEmpty(example))
        {
            if (contract is not null)
            {
                try
                {
                    media["example"] = JsonNode.Parse(example);
                }
                catch (System.Text.Json.JsonException)
                {
                    // A bad example must not make the contract unavailable.
                }
            }
            else
            {
                media["example"] = example;
            }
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
