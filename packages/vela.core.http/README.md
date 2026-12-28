# vela.core.http

REST servers with JWT, roles, CORS, OpenAPI, TLS and WebSockets.

```vela
include vela.core.http as http;

fn main() -> Int {
    let server = http.create_server("127.0.0.1", 8080);
    http.get(server, "/health", fn() -> Text {
        return "{\"status\":\"ok\"}";
    });
    return http.run(server);
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.14.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `http.use_jwt(HttpServer, Text, Text, Text) -> Void` |
| `http.use_jwt_keys(HttpServer, Text, Text, fn() -> Text) -> Void` |
| `http.use_jwt_public_keys(HttpServer, Text, Text, fn() -> Text) -> Void` |
| `http.claim(HttpRequest, Text) -> Text` |
| `http.has_role(HttpRequest, Text) -> Bool` |
| `http.allow_origin(HttpServer, Text) -> Void` |
| `http.rate_limit(HttpServer, Int, Int, Text) -> Void` |
| `http.rate_limit(HttpServer, Int, Int) -> Void` |
| `http.trust_proxy(HttpServer, Text) -> Void` |
| `http.use_security_headers(HttpServer) -> Void` |
| `http.use_tls(HttpServer, Text, Text) -> Void` |
| `http.use_logging(HttpServer) -> Void` |
| `http.health(HttpServer, fn() -> Bool) -> Void` |
| `http.websocket(HttpServer, Text, fn(Text) -> Text) -> Void` |
| `http.middleware_async(HttpServer, fn(HttpRequest) -> Future<Option<HttpResponse>>) -> Void` |
| `http.middleware(HttpServer, fn(HttpRequest) -> Option<HttpResponse>) -> Void` |
| `http.route_async(HttpServer, Text, Text, fn(HttpRequest) -> Future<HttpResponse>) -> Void` |
| `http.route(HttpServer, Text, Text, fn(HttpRequest) -> HttpResponse) -> Void` |
| `http.response(Int, Text) -> HttpResponse` |
| `http.created(Text, Text) -> HttpResponse` |
| `http.with_header(HttpResponse, Text, Text) -> HttpResponse` |
| `http.add_header(Text, Text, Text) -> Text` |
| `http.describe_query_int(HttpServer, Text, Text, Text, Int, Int, Int) -> Void` |
| `http.param(HttpRequest, Text) -> Text` |
| `http.query(HttpRequest, Text) -> Text` |
| `http.header(HttpRequest, Text) -> Text` |
| `http.param_int(HttpRequest, Text) -> Option<Int>` |
| `http.query_int(HttpRequest, Text) -> Option<Int>` |
| `http.create_server(Text, Int) -> HttpServer` |
| `http.use_swagger(HttpServer, Text, Text, Text) -> Void` |
| `http.describe(HttpServer, Text, Text, Text, Text, Text, Text, Text, Bool) -> Void` |
| `http.start(HttpServer) -> Int` |
| `http.run(HttpServer) -> Int` |
| `http.stop(HttpServer) -> Void` |
| `http.set_max_body(HttpServer, Int) -> Void` |
| `http.set_concurrency(HttpServer, Int) -> Void` |
| `http.cached_get(HttpServer, Text, Int, fn() -> Text) -> Void` |
| `http.client_get(Text, Int, Text) -> Text` |
| `http.client_post(Text, Int, Text, Text) -> Text` |
| `http.request_get(Text, Int) -> Text` |
| `http.request_post(Text, Text, Text, Int) -> Text` |
| `http.request_send(Text, Text, Text, Text, Int, Int) -> HttpResponse` |
| `http.request_get_detailed(Text, Text, Int) -> HttpResponse` |
| `http.request_post_detailed(Text, Text, Text, Int) -> HttpResponse` |
| `http.request_stream(Text, Text, Int) -> HttpStream` |
| `http.stream_read(HttpStream, Int) -> Text` |
| `http.stream_close(HttpStream) -> Void` |
| `http.request_get_async(Text, Int, Cancellation) -> Future<Text>` |
| `http.request_post_async(Text, Text, Text, Int, Cancellation) -> Future<Text>` |
| `http.request_send_async(Text, Text, Text, Text, Int, Int, Cancellation) -> Future<HttpResponse>` |
| `http.request_get_detailed_async(Text, Text, Int, Cancellation) -> Future<HttpResponse>` |
| `http.request_post_detailed_async(Text, Text, Text, Int, Cancellation) -> Future<HttpResponse>` |
| `http.request_stream_async(Text, Text, Int, Cancellation) -> Future<HttpStream>` |
| `http.stream_read_async(HttpStream, Int, Cancellation) -> Future<Text>` |

The guide explains the arguments of these functions: `http.controller`, `http.issue_token`, `http.contract`, `http.describe_query`, `http.get`, `http.post`, `http.put`, `http.delete`, `http.get_with_headers`, `http.post_with_headers`, `http.put_with_headers`, `http.delete_with_headers`.

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/guides/rest.html).
