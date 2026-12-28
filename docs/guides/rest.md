---
title: REST APIs
description: Serve typed JSON, make cancellable HTTP requests and read UTF-8 responses in chunks with vela.core.http.
---

# REST APIs

[Try the local clients and servers](../examples/network-services).

The following example uses a text handler. The [Tasks API](/overview/tareas) demonstrates `http.route`, `HttpRequest`, status codes, parameters, headers, typed JSON, dependency injection and persistence.

`vela.core.http` starts a Kestrel server and maps routes to Vela functions.
The simple handlers below return the response body as text. Use `http.route` or `http.route_async` to choose the status and headers too.

```vela
include vela.core.http as http;
include vela.core.console as console;

fn main() -> Int {
    let server = http.create_server("127.0.0.1", 0);
    http.get(server, "/health", fn() -> Text {
        return "{\"ok\":true}";
    });
    http.post(server, "/echo", fn(body: Text) -> Text {
        return body;
    });
    let port = http.start(server);
    console.write_line(http.client_get("127.0.0.1", port, "/health"));
    http.stop(server);
    return 0;
}
```

## API surface

| Call | Role |
| --- | --- |
| `create_server(host, port)` | Port `0` = ephemeral |
| `get` / `post` / `put` / `delete` | Register routes |
| `get_with_headers` / `post_with_headers` / … | Routes whose handler also receives request headers (for authentication) |
| `start` / `run` / `stop` | Lifecycle |
| `client_get` / `client_post` | Loopback helpers |
| `request_send` / `request_get_detailed` / `request_post_detailed` | Full client returning status, body, headers, and final URL |
| `request_*_async` / `stream_read_async` | [Make a request or read a chunk with cancellation](#async-client) |
| `add_header` | One more header for a request, checked |
| `request_stream` / `stream_read` / `stream_close` | [Read a response in chunks](#streaming) |
| `set_max_body` | Body size limit (oversized bodies answer 413) |
| `middleware` / `middleware_async` | A function that sees each request before its route, and can answer it |
| `use_logging` | One line of JSON for each request and each failure |
| `rate_limit` / `trust_proxy` / `use_security_headers` | [Limit each client, run behind a proxy and protect browsers](./protect-api#limits) |
| `route` / `route_async` / `response` / `created` / `with_header` | [Handle typed JSON](#typed-json) and set the response status and headers |
| `use_swagger` / `describe` | Offline Swagger UI at `/swagger` and OpenAPI 3.0.3 JSON at `/swagger/v1/swagger.json` |

Importing this module sets `RequiresHttp` and references `Vela.Http.Runtime`.

## Asynchronous HTTP client {#async-client}

Each call returns a `Future<T>`. Use `await` in an `async fn` to get the value shown below. The last argument is a `Cancellation` token. For the synchronous call, drop `_async` and the token.

| Call in `vela.core.http` | Value after `await` |
| --- | --- |
| `request_get_async(url, timeout_ms, token)` | `Text` body, even for an HTTP error |
| `request_post_async(url, body, content_type, timeout_ms, token)` | `Text` body for 2xx; other statuses raise `VelaNetworkException` |
| `request_get_detailed_async(url, headers, timeout_ms, token)` | `HttpResponse` |
| `request_post_detailed_async(url, body, headers, timeout_ms, token)` | `HttpResponse` |
| `request_send_async(method, url, body, headers, timeout_ms, max_redirects, token)` | `HttpResponse` |
| `request_stream_async(url, headers, timeout_ms, token)` | `HttpStream` for a GET |
| `stream_read_async(stream, max_bytes, token)` | `Text` from the next chunk |

Use an absolute HTTP or HTTPS URL. Pass `""` for no extra headers or build them with [`http.add_header`](#client-safety-defaults). To inspect a 4xx or 5xx response, use a detailed call or `request_send_async`. The `HttpResponse` gives you `.status`, `.headers`, `.url` (after redirects) and `.body`.

- **Cancellation.** Import [`vela.concurrent`](./concurrency) as `concurrent`. Create a token with `concurrent.create()` and call `concurrent.cancel(token)` to interrupt pending operations that use it. They raise `VelaCancellationException`.
- **Deadline.** `timeout_ms` is a positive `Int` in milliseconds. For a buffered request, one deadline covers redirects, headers and the entire body. A timeout or a body over **32 MiB after decompression** raises `VelaNetworkException`.
- **Redirects.** `request_send` and `request_send_async` accept `max_redirects` from 0 to 50. Use 0 to inspect the first redirect. The other `request_*` calls follow up to 10.
- **Local calls.** `client_get` and `client_post` have a 15-second deadline and a 32 MiB response limit after decompression.

### Read a response in chunks {#streaming}

Use `request_stream` or `request_stream_async` for large responses. Check `.status`, `.headers` or `.url` before reading. Register `defer http.stream_close(stream);` as soon as the stream opens. Pass a token to each asynchronous read, even if you used the same token to open the stream.

The opening deadline covers redirects and response headers. Each `stream_read` or `stream_read_async` gets a fresh deadline of `timeout_ms`. If the server stays silent until that deadline, the read raises `VelaNetworkException`. Overlapping reads on one stream also raise this exception.

`max_bytes` must be between **1 and 16,777,216 bytes** (16 MiB). It limits each network read. If a read yields only part of a UTF-8 character, both functions keep reading under the same deadline. If the stream ends mid-character, they return the replacement character `U+FFFD` before reporting the end.

**Only `""` signals the end of the stream.** A short chunk can still be followed by more data.

### Connection reuse {#connection-pool}

The `request_*` calls share a connection pool. Set these environment variables before starting the program. Missing or invalid values use the defaults.

| Variable | Controls | Accepted values | Default |
| --- | --- | --- | --- |
| `VELA_HTTP_LIFETIME_SECONDS` | Connection lifetime in seconds | 1–86,400 | 120 |
| `VELA_HTTP_IDLE_SECONDS` | Seconds an unused connection stays in the pool | 1–86,400 | 60 |
| `VELA_HTTP_CONNECTIONS` | Maximum connections per server | 1–65,536 | 2,147,483,647 |

The idle limit applies between requests. `timeout_ms` controls how long a read can wait for data.

## Typed JSON routes {#typed-json}

Register `http.route(server, method, path, handler)` before starting the server. The handler takes an `HttpRequest` and returns an `HttpResponse`. For an `async fn`, use `http.route_async` with the same arguments. Pass `request.cancellation` to outgoing calls to stop waiting if the caller disconnects.

The compiler recognizes two shortcuts that avoid intermediate text when UTF-8 bytes are available:

- **Read.** Pass `request.body` or `reply.body` directly to [a JSON reader](./json#functions), where the variable is an `HttpRequest` or `HttpResponse`. `json.read<T>` returns a `Result<T, Text>` with the value or a diagnostic. `json.read_partial<T>` also accepts unknown fields, but still rejects missing required fields, duplicate known fields and wrong types. `json.deserialize<T>` returns an `Option<T>`.
- **Write.** Use `http.response(200, json.serialize(item))` or `http.created("/items/1", json.serialize(item))`. `created` sets status 201 and uses the local path as `Location`. The default content type is `application/json; charset=utf-8`.

You can still read `.body` as `Text`. Saving the text in a variable first uses the regular text path with the same JSON validation rules.

The server accepts request bodies up to **1 MiB** by default. Call `http.set_max_body(server, bytes)` before starting it to change the limit. The server clamps the setting to the range from 256 bytes to 64 MiB and responds with **413** if the request is too large.

This local example posts a record and then reads two letters with a one-byte limit per network read:

```vela
include vela.core.http as http;
include vela.core.json as json;
include vela.concurrent as concurrent;

record Item { @required name: Text; }

fn echo(request: HttpRequest) -> HttpResponse {
    match json.read<Item>(request.body) {
        case Ok(item) { return http.response(200, json.serialize(item)); }
        case Err(problem) { return http.response(400, json.quote(problem)); }
    }
}

async fn main() -> Void {
    let server = http.create_server("127.0.0.1", 0);
    http.route(server, "POST", "/echo", echo);
    http.route(server, "GET", "/letters", fn(req: HttpRequest) -> HttpResponse {
        return http.with_header(http.response(200, "éñ"), "Content-Type", "text/plain");
    });
    let port = http.start(server);
    defer http.stop(server);
    let url = $"http://127.0.0.1:{port}";
    let token = concurrent.create();
    let headers = http.add_header("", "Content-Type", "application/json");
    let body = json.serialize(Item("café"));
    let reply = await http.request_post_detailed_async(url + "/echo", body, headers, 5000, token);
    if reply.status != 200 {
        print(reply.status);
        print(reply.body);
        return;
    }
    match json.read<Item>(reply.body) {
        case Ok(item) { print(item.name); }
        case Err(problem) { print(problem); }
    }

    let stream = await http.request_stream_async(url + "/letters", "", 5000, token);
    defer http.stream_close(stream);
    if stream.status != 200 { print(stream.status); return; }
    while true {
        let chunk = await http.stream_read_async(stream, 1, token);
        if chunk == "" { break; }
        print(chunk);
    }
}
```

It prints `café`, `é` and `ñ` on separate lines. Change `Item("café")` to `Item("")` to see the route return 400 for an empty name.

## Limit concurrent work and cache public data {#server-load}

Before starting the server, `http.set_concurrency(server, maximum)` sets a limit of 1 to 65,536 simultaneous requests. Excess requests get 503 with a one-second retry delay. Measure rejected requests alongside throughput.

Use `http.cached_get(server, path, seconds, create)` only for public text independent of the caller. The lifetime is 1–3,600 seconds. Filters still run. Requests with a query string, credentials, cookies or `Cache-Control` bypass the shared entry. Responses over 1 MiB are served without caching. A client that accepts gzip can receive a compressed copy when it saves space. Concurrent misses can call `create` more than once.

For a JSON array already in memory, `json.each(text, visit)` passes each element's original JSON text, including quotes around strings. Returning `false` stops before parsing the next element. The count includes the element that stopped the visit. Traverse the whole array to validate the entire input.

## Filters {#filters}

`http.middleware` adds a function that runs before every answer of the server: typed routes, `get` / `post` / `put` / `delete`, controllers, GraphQL, Swagger, WebSockets and paths without a route. The filters run in order, and the first response ends the request.

```vela
http.middleware(server, fn(request: HttpRequest) -> Option<HttpResponse> {
    if crypto.constant_time_equals(http.header(request, "X-Key"), key) {
        return none<HttpResponse>();
    }
    return some<HttpResponse>(http.response(401, "{}"));
});
```

- `request.path` has the spelling of the route in the program, whatever the client writes. For a path without a route it is the one that arrived.
- `/health/live` and `/health/ready` answer without the filters, because the systems that check them send no credentials. They return a status and no data.
- `http.use_jwt` checks its tokens before the filters.

## Failures of a handler {#handler-failures}

The client of a failed handler receives status 500 and `{"error":"internal_error"}`, because the reason can have private data. The server writes the reason and its line to standard error, or to the log after `http.use_logging`:

```text
error: GET /orders/{id}: The database is locked. (src/orders.vela:18:12)
```

The line names the route and not the path, which can have personal data. `VELA_BACKTRACE=1` adds the .NET stack trace. A request that arrives incomplete returns 400 and is not a failure of the program.

## Controllers {#controllers}

A controller is a class whose methods answer requests. The path of a route follows the path of the controller, and an empty path is the path of the controller itself.

```vela
include vela.core.http as http;

@controller("/items")
class Items() {
    @route("GET", "")
    fn list(req: HttpRequest) -> HttpResponse {
        return http.response(200, "[]");
    }

    @route("GET", "/{id}")
    fn find(req: HttpRequest) -> HttpResponse {
        return http.response(200, http.param(req, "id"));
    }
}

fn main() -> Void {
    let server = http.create_server("127.0.0.1", 0);
    http.controller(server, Items());
    let port = http.start(server);
    print(http.client_get("127.0.0.1", port, "/items"));
    print(http.client_get("127.0.0.1", port, "/items/7"));
    http.stop(server);
}
```

It prints `[]` and `7`.

## Headers of the response {#response-headers}

`http.with_header` returns the response with one more header. A second call with the same name replaces the value. `Set-Cookie` is the exception, because an answer can set several cookies.

```vela
http.route(server, "GET", "/report.csv", fn(request: HttpRequest) -> HttpResponse {
    let report = http.with_header(http.response(200, "id\n1"), "Content-Type", "text/csv");
    return http.with_header(report, "Cache-Control", "no-store");
});
```

The function raises `VelaNetworkException` for a value with a line break or another control character, so a value that comes from a user cannot add a header or change the body. A value can only have visible ASCII characters and spaces. The server writes `Content-Length`, `Transfer-Encoding` and `Connection`, and a program cannot set them.

## Failures {#failures}

A busy port, a refused connection, a timeout and a wrong address raise `VelaNetworkException`. `client_get` and `request_post` also raise it when the status is not a success. `client_post` and `request_get` return the body and do not show the status. Use `request_send` or the `_detailed` functions to read the status. See the [complete example](./failures).

## Client safety defaults

The client does not keep cookies. A program that needs the session of another service reads `Set-Cookie` from the headers of the answer and sends it in the header `Cookie`, so the session of one user never goes in the request of another one.

If a redirect would resend a nonempty body to a different scheme, host or port, the client raises `VelaNetworkException` before contacting the new origin. This also applies to `client_post`. A POST redirected with 301, 302 or 303 becomes a GET with no body. Pass a single valid media type such as `application/json` to `request_post` and `request_post_async`.

When a redirect changes the scheme, host or port, only these headers
follow it: `Accept`, `Accept-Encoding`, `Accept-Language`,
`Cache-Control`, `Content-Type`, `Content-Encoding`, `Content-Language`,
`If-Modified-Since`, `If-None-Match`, `Range` and `User-Agent`. Before sending
credentials or a body to a redirect target, disable redirects, check `Location` against
the origins you trust and make a new request.

The headers of a request are lines of text. Build them with `http.add_header`,
which raises `VelaNetworkException` when a name or a value has a line break:

```vela
let headers = http.add_header("", "X-User", name);
let all = http.add_header(headers, "Accept", "application/json");
let answer = http.request_send("GET", url, "", all, 5000, 5);
```

The [REST example](/examples/rest-api) shows an
authorized route built with `post_with_headers`.

The [OpenAPI and Swagger guide](/guides/swagger) covers route descriptions,
Bearer metadata, reserved paths, and the generated API template that enables
Swagger by default.

::: warning
The server uses HTTP without encryption. Call `http.use_tls`, which accepts TLS 1.2 and 1.3, or put TLS in front
of it before you publish it. Then [protect the routes](./protect-api) with roles,
policies and tokens, and add [filters and limits](../examples/http-pipeline).
:::
