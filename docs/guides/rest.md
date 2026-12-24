---
title: REST APIs
description: Host JSON HTTP APIs with vela.core.http.
---

# REST APIs

[Try the local clients and servers](../examples/network-services).

The following example uses a text handler. The [Tasks API](/overview/tareas) demonstrates `http.route`, `HttpRequest`, status codes, parameters, headers, typed JSON, dependency injection and persistence.

`vela.core.http` starts a Kestrel server and maps routes to Vela lambdas.
Handlers return response body text (typically JSON).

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
| `add_header` | One more header for a request, checked |
| `request_stream` / `stream_read` / `stream_close` | Chunked response reading with a per-read timeout |
| `set_max_body` | Body size limit (oversized bodies answer 413) |
| `middleware` / `middleware_async` | A function that sees each request before its route, and can answer it |
| `use_logging` | One line of JSON for each request and each failure |
| `rate_limit` / `trust_proxy` / `use_security_headers` | [Limit each client, run behind a proxy and protect browsers](./protect-api#limits) |
| `route` / `response` / `created` / `with_header` | Handlers that choose the status and the headers of the answer |
| `use_swagger` / `describe` | Offline Swagger UI at `/swagger` and OpenAPI 3.0.3 JSON at `/swagger/v1/swagger.json` |

Importing this module sets `RequiresHttp` and references `Vela.Http.Runtime`.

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

When a redirect goes to another origin, or from HTTPS to HTTP, only headers that
cannot be secret follow it: `Accept`, `Accept-Encoding`, `Accept-Language`,
`Cache-Control`, `Content-Type`, `Content-Encoding`, `Content-Language`,
`If-Modified-Since`, `If-None-Match`, `Range` and `User-Agent`. To send a key to
the second server, pass `0` as the last argument of `request_send`, read
`Location` and send a new request.

The headers of a request are lines of text. Build them with `http.add_header`,
which raises `VelaNetworkException` when a name or a value has a line break:

```vela
let headers = http.add_header("", "X-User", name);
let all = http.add_header(headers, "Accept", "application/json");
let answer = http.request_send("GET", url, "", all, 5000, 5);
```

Buffered responses are capped at 32 MiB; stream larger bodies
with `request_stream`. The [REST example](/examples/rest-api) shows an
authorized route built with `post_with_headers`.

The [OpenAPI and Swagger guide](/guides/swagger) covers route descriptions,
Bearer metadata, reserved paths, and the generated API template that enables
Swagger by default.

::: warning
The server uses HTTP without encryption. Call `http.use_tls`, which accepts TLS 1.2 and 1.3, or put TLS in front
of it before you publish it. Then [protect the routes](./protect-api) with roles,
policies and tokens, and add [filters and limits](../examples/http-pipeline).
:::
