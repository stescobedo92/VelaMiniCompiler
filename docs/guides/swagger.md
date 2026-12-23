---
title: OpenAPI and Swagger
description: Enable the offline Swagger UI, describe routes, use Bearer authorization, and serve a deterministic OpenAPI 3.0.3 document from vela.core.http.
---

# OpenAPI and Swagger

[Create and list tasks in the interactive Swagger UI](../overview/tareas).

The [Tasks example](/overview/support#swagger) includes record and array schemas, route and query parameters, and indented JSON in the live **Response** panel. See the [full Tasks API](/overview/tareas) for the handlers and tests.

`vela.core.http` can expose the developer experience ASP.NET developers expect from a Web API: start the application, open `/swagger`, inspect operations, and execute requests from the browser.

Call `http.use_swagger` before `start` or `run`:

```vela
include vela.core.http as http;

fn main() -> Int {
    let server = http.create_server("127.0.0.1", 8080);
    http.use_swagger(server, "Orders API", "v1", "Order operations.");
    http.get(server, "/health", fn() -> Text {
        return "{\"ok\":true}";
    });
    return http.run(server);
}
```

Then open:

- `http://127.0.0.1:8080/swagger`
- `http://127.0.0.1:8080/swagger/index.html`
- `http://127.0.0.1:8080/swagger/v1/swagger.json`

Projects created with `vela new api <name>` already call `use_swagger` and describe their starter routes, so Swagger is available on the first run.

## Describing operations

Every mapped route receives a default operation ID, summary, and tag. Use `http.describe` when an operation needs useful prose, examples, a grouping tag, or Bearer security. Descriptions may be registered before or after the route itself.

```vela
http.describe(
    server,
    "POST",
    "/orders",
    "Create order",
    "Creates an order and returns the accepted payload.",
    "Orders",
    "{\"item\":\"book\",\"quantity\":1}",
    "{\"accepted\":true}",
    true
);
http.post_with_headers(server, "/orders", fn(body: Text, headers: Text) -> Text {
    return body;
});
```

The arguments after the path are summary, description, tag, request example, response example, and whether Bearer authorization is required.

Vela HTTP handlers exchange raw text bodies, so the generated document truthfully models request and success payloads as `application/json` strings with optional examples. It does not invent object schemas that the runtime cannot validate.

## Query parameters {#query-parameters}

`http.describe_query<T>` documents one parameter of the query. The route must come from `http.route`, whose handler can read the query. Describe the route and register its contract first. `T` is `Text`, `Bool`, `Int`, `Long`, `UInt`, `Float`, `Double`, `Decimal`, `Uuid` or `Date`. The arguments after the path are the name, the description and whether the parameter is required.

```vela
http.describe(server, "GET", "/orders", "Orders", "Lists the orders.", "Orders", "", "[]", false);
http.contract<List<Text>>(server, "GET", "/orders", 200);
http.describe_query<Text>(server, "GET", "/orders", "customer", "Name of the customer.", false);
http.describe_query<Date>(server, "GET", "/orders", "since", "Orders from this day.", true);
http.describe_query_int(server, "GET", "/orders", "limit", 1, 100, 20);
```

`http.describe_query_int` also documents the minimum, the maximum and the default value. The description does not check the request. The handler must do it.

## What the UI provides

The UI is embedded in `Vela.Http.Runtime` and works offline—no CDN, npm package, or internet connection is required at application runtime. It supports:

- operation filtering by tag, method, path, and summary;
- grouped expandable operations;
- editable request bodies prefilled from OpenAPI examples;
- **Try it out** and **Execute** against the same origin;
- generated `curl` commands with bearer tokens redacted;
- an **Authorize** dialog that keeps the token only in page memory;
- response status and body inspection.

The JSON endpoint is generated from the live route table on each request, is deterministically ordered, and is returned with `Cache-Control: no-store`. The UI is served with a restrictive content-security policy and `X-Content-Type-Options: nosniff`.

## Bearer authorization

Describing an operation with `requires_authorization=true` adds the shared `BearerAuth` HTTP security scheme and an operation-level security requirement. Swagger metadata does not authenticate requests by itself: keep the real check in a header-aware handler.

```vela
http.post_with_headers(server, "/orders", fn(body: Text, headers: Text) -> Text {
    // Check the Authorization header here before trusting the body.
    return body;
});
```

See the authorized REST example for a complete header check.

## Reserved paths and lifecycle

When Swagger is enabled, these GET paths are reserved:

- `/swagger`
- `/swagger/`
- `/swagger/index.html`
- `/swagger/v1/swagger.json`

Registering a conflicting GET route fails fast. Enabling Swagger after the server has started also fails, instead of silently leaving the UI unavailable. Route descriptions can be updated after startup because the OpenAPI document is built dynamically, but route and Swagger enablement remain composition-time operations.

## Production notes

Swagger is a development and integration surface. Consider disabling it, placing it behind an authenticated reverse proxy, or restricting network access in production. The Kestrel host still needs TLS in front of it for public traffic. Examples should never contain real tokens, personal data, or production payloads.

Next: run [`api-swagger.vela`](https://github.com/stescobedo92/VelaMiniCompiler/blob/master/examples/api-swagger.vela), which starts on an ephemeral port and reads both Swagger endpoints before shutting down.
