---
title: Swagger-enabled API
description: An ephemeral Kestrel API that describes its operations and verifies its own Swagger endpoints.
---

# Swagger-enabled API

From `examples/api-swagger.vela`. The program starts on port `0`, reads its own OpenAPI document and Swagger UI, and then stops. Replace the self-check with `http.run(server)` when you want to browse it interactively.

```vela
include vela.core.http as http;
include vela.core.console as console;
include vela.core.text as text;

fn main() -> Int {
    let server = http.create_server("127.0.0.1", 0);
    http.use_swagger(server, "Orders API", "v1", "A small orders API with Swagger UI.");
    http.describe(
        server, "GET", "/health", "Health check", "Returns service health.",
        "System", "", "{\"ok\":true}", false
    );
    http.describe(
        server, "POST", "/orders", "Create order", "Echoes a new order payload.",
        "Orders", "{\"item\":\"book\",\"quantity\":1}", "{\"accepted\":true}", true
    );
    http.get(server, "/health", fn() -> Text { return "{\"ok\":true}"; });
    http.post_with_headers(server, "/orders", fn(body: Text, headers: Text) -> Text {
        return body;
    });

    let port = http.start(server);
    let document = http.client_get("127.0.0.1", port, "/swagger/v1/swagger.json");
    let ui = http.client_get("127.0.0.1", port, "/swagger");
    http.stop(server);
    console.write_line("OpenAPI bytes: " + text.from_int(text.length(document)));
    console.write_line("Swagger UI bytes: " + text.from_int(text.length(ui)));
    return 0;
}
```

The output reports the current byte lengths of the generated JSON and embedded HTML. Those counts can change as descriptions and UI behavior evolve; the stable contract is that both endpoints answer successfully and the JSON describes `/health` and `/orders`.

What to notice:

- `use_swagger` is explicit in hand-written servers and is already present in `vela new api` projects.
- `describe` accepts examples and a Bearer requirement; it does not perform authentication itself.
- The `/orders` handler still needs its own authorization check before trusting a request.
- No CDN is involved. The OpenAPI document and UI are served by the application process.

Next: [a GUI workspace](/examples/gui-workspace).
