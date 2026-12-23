using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Vela.Runtime;

namespace Vela.Http.Graphql;

/// <summary>
/// Serves a schema as the GraphQL over HTTP specification describes: POST with a JSON body, GET for queries, and
/// server-sent events for subscriptions.
/// </summary>
internal static class GraphqlEndpoint
{
    private const string GraphqlJsonType = "application/graphql-response+json";
    private const string EventStreamType = "text/event-stream";

    // Proxies usually close a connection that stays silent for a minute.
    private static readonly TimeSpan KeepAlive = TimeSpan.FromSeconds(15);

    /// <param name="http">The request.</param>
    /// <param name="schema">The schema to run.</param>
    /// <param name="text">The body, if a filter has read it already.</param>
    public static async Task HandleAsync(HttpContext http, VelaGraphqlSchema schema, string? text = null)
    {
        JsonDocument? body = null;
        try
        {
            GraphqlRequest request;
            try
            {
                if (HttpMethods.IsGet(http.Request.Method))
                {
                    var query = http.Request.Query;
                    body = query["variables"].ToString() is { Length: > 0 } variables ? JsonDocument.Parse(variables) : null;
                    request = new GraphqlRequest(query["query"].ToString(), query["operationName"], body?.RootElement, IsReadOnly: true);
                }
                else
                {
                    // Browsers cannot send this type to another site without asking it first, which prevents forged requests.
                    if (!http.Request.HasJsonContentType())
                    {
                        await RejectAsync(http, StatusCodes.Status415UnsupportedMediaType, "Send the request as application/json.");
                        return;
                    }

                    body = text is null ? await JsonDocument.ParseAsync(http.Request.Body, cancellationToken: http.RequestAborted) : JsonDocument.Parse(text);
                    request = Read(body.RootElement);
                }
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException)
            {
                // InvalidOperationException reports text with an incomplete Unicode character.
                await RejectAsync(http, StatusCodes.Status400BadRequest, "The request is not valid JSON.");
                return;
            }
            catch (BadHttpRequestException exception)
            {
                await RejectAsync(http, exception.StatusCode, "The request is too large or incomplete.");
                return;
            }
            catch (GraphqlRequestException exception)
            {
                await RejectAsync(http, StatusCodes.Status400BadRequest, exception.Message);
                return;
            }

            if (string.IsNullOrWhiteSpace(request.Query))
            {
                await RejectAsync(http, StatusCodes.Status400BadRequest, "The request needs a 'query'.");
                return;
            }

            await RespondAsync(http, schema, request);
        }
        finally
        {
            body?.Dispose();
        }
    }

    private static GraphqlRequest Read(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object)
        {
            throw new GraphqlRequestException("The request must be a JSON object. Batches of requests are not supported.");
        }

        return new GraphqlRequest(ReadText("query") ?? "", ReadText("operationName"),
            body.TryGetProperty("variables", out var variables) ? variables : null);

        string? ReadText(string name) => !body.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null ? null
            : value.ValueKind == JsonValueKind.String ? value.GetString()
            : throw new GraphqlRequestException($"'{name}' must be text.");
    }

    private static async Task RespondAsync(HttpContext http, VelaGraphqlSchema schema, GraphqlRequest request)
    {
        using var response = new GraphqlResponse(request.Query);
        var acceptsEvents = Accepts(http, EventStreamType);
        var outcome = await schema.ExecuteAsync(request, response, http, http.RequestAborted);
        switch (outcome.Status)
        {
            case GraphqlStatus.WrongMethod:
                http.Response.Headers.Allow = HttpMethods.Post;
                await SendAsync(http, response, StatusCodes.Status405MethodNotAllowed);
                break;
            case GraphqlStatus.Invalid:
                // Clients of the older application/json type expect every GraphQL error in a successful response.
                await SendAsync(http, response, acceptsEvents || Accepts(http, GraphqlJsonType) ? StatusCodes.Status400BadRequest : StatusCodes.Status200OK);
                break;
            case GraphqlStatus.Subscription when !acceptsEvents:
                await RejectAsync(http, StatusCodes.Status406NotAcceptable, $"A subscription needs the header 'Accept: {EventStreamType}'.");
                break;
            case GraphqlStatus.Subscription:
                await StreamAsync(http, schema, request.Query, outcome.Context!, outcome.Subscription!);
                break;
            case GraphqlStatus.Completed when acceptsEvents:
                StartEvents(http);
                await SendEventAsync(http, response);
                await CompleteAsync(http);
                break;
            default:
                await SendAsync(http, response, StatusCodes.Status200OK);
                break;
        }
    }

    private static async Task StreamAsync(
        HttpContext http, VelaGraphqlSchema schema, string document, GraphqlContext context, GraphqlPlanField field)
    {
        var stopping = http.RequestServices.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
        using var ending = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, stopping);
        var cancellation = ending.Token;
        var (stream, error) = await ((GraphqlSubscriptionField)field.Field!).SubscribeAsync(context, field);
        StartEvents(http);
        if (stream is null)
        {
            using var response = new GraphqlResponse(document);
            VelaGraphqlSchema.WriteFailure(response, error!, field.Location);
            await SendEventAsync(http, response);
            await CompleteAsync(http);
            return;
        }

        try
        {
            // Sends the headers, so the client knows that the subscription is open before the first event.
            await http.Response.Body.FlushAsync(cancellation);
            while (await WaitAsync(http, stream.WaitAsync(cancellation), cancellation))
            {
                var current = context.ForEvent();
                if (stream.Next(current) is not { } value)
                {
                    continue;
                }

                using var response = new GraphqlResponse(document);
                await schema.WriteDataAsync(response, current, async () => new GraphqlEventColumn(field, await value));
                await SendEventAsync(http, response);
            }

            await CompleteAsync(http);
        }
        catch (Exception exception) when (exception is OperationCanceledException or VelaCancellationException && !http.RequestAborted.IsCancellationRequested)
        {
            // The server is stopping. Without the last event, the client knows that it can connect again.
        }
        finally
        {
            stream.Dispose();
        }
    }

    private static async ValueTask<bool> WaitAsync(HttpContext http, ValueTask<bool> next, CancellationToken cancellation)
    {
        if (next.IsCompletedSuccessfully)
        {
            return next.Result;
        }

        var waiting = next.AsTask();
        while (true)
        {
            try
            {
                return await waiting.WaitAsync(KeepAlive, cancellation);
            }
            catch (TimeoutException)
            {
                await http.Response.Body.WriteAsync(":\n\n"u8.ToArray(), cancellation);
                await http.Response.Body.FlushAsync(cancellation);
            }
        }
    }

    private static void StartEvents(HttpContext http)
    {
        http.Response.ContentType = EventStreamType;
        http.Response.Headers.CacheControl = "no-store";

        // Asks proxies such as nginx to send every event at once.
        http.Response.Headers["X-Accel-Buffering"] = "no";
    }

    // The response is JSON without line breaks, so it fits in one line of data.
    private static async Task SendEventAsync(HttpContext http, GraphqlResponse response)
    {
        var writer = http.Response.BodyWriter;
        System.Buffers.BuffersExtensions.Write(writer, "event: next\ndata: "u8);
        System.Buffers.BuffersExtensions.Write(writer, response.Content.Span);
        System.Buffers.BuffersExtensions.Write(writer, "\n\n"u8);
        await writer.FlushAsync(http.RequestAborted);
    }

    private static async Task CompleteAsync(HttpContext http) =>
        await http.Response.BodyWriter.WriteAsync("event: complete\ndata: \n\n"u8.ToArray(), http.RequestAborted);

    private static async Task RejectAsync(HttpContext http, int status, string message)
    {
        using var response = new GraphqlResponse("");
        VelaGraphqlSchema.WriteFailure(response, message, null);
        await SendAsync(http, response, status);
    }

    private static async Task SendAsync(HttpContext http, GraphqlResponse response, int status)
    {
        http.Response.StatusCode = status;
        http.Response.ContentType = Accepts(http, GraphqlJsonType) ? GraphqlJsonType + "; charset=utf-8" : "application/json; charset=utf-8";
        http.Response.Headers.Vary = "Accept";
        http.Response.ContentLength = response.Length;
        await http.Response.Body.WriteAsync(response.Content, http.RequestAborted);
    }

    private static bool Accepts(HttpContext http, string type)
    {
        foreach (var accepted in http.Request.GetTypedHeaders().Accept)
        {
            if (accepted.MediaType.Equals(type, StringComparison.OrdinalIgnoreCase) && accepted.Quality is null or > 0)
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>The data of one event of a subscription.</summary>
internal sealed class GraphqlEventColumn(GraphqlPlanField field, GraphqlColumn value) : GraphqlColumn
{
    internal override bool Write(GraphqlResponse response)
    {
        response.SetPath(response.Enter(), field);
        response.Byte((byte)'{');
        response.Raw(field.Key);
        var isValid = value.Write(response);
        response.Byte((byte)'}');
        response.Leave();
        return isValid;
    }
}
