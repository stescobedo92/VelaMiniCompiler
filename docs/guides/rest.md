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
| `request_stream` / `stream_read` / `stream_close` | Chunked response reading with a per-read timeout |
| `set_max_body` | Body size limit (oversized bodies answer 413) |
| `route` / `response` / `created` / `with_header` | Handlers that choose the status and the headers of the answer |
| `use_swagger` / `describe` | Offline Swagger UI at `/swagger` and OpenAPI 3.0.3 JSON at `/swagger/v1/swagger.json` |

Importing this module sets `RequiresHttp` and references `Vela.Http.Runtime`.
Handler failures answer a generic `{"error":"internal_error"}` instead of
leaking exception messages.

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

Redirects are followed manually so credential headers (`Authorization`,
cookies, API keys) are dropped when a redirect crosses origins or downgrades
HTTPS to HTTP. Buffered responses are capped at 32 MiB; stream larger bodies
with `request_stream`. The [REST example](/examples/rest-api) shows an
authorized route built with `post_with_headers`.

The [OpenAPI and Swagger guide](/guides/swagger) covers route descriptions,
Bearer metadata, reserved paths, and the generated API template that enables
Swagger by default.

::: warning
The server uses HTTP without encryption. Call `http.use_tls` or put TLS in front
of it before you publish it. Then [protect the routes](./protect-api) with roles,
policies and tokens, and add [filters and limits](../examples/http-pipeline).
:::
