---
title: REST API with an authorized route
description: A Kestrel-hosted JSON API whose POST route checks the Authorization header, exercised by its own client.
---

# REST API with an authorized route

Based on `examples/api-rest.vela`, extended with a header-aware route. The
program starts on an ephemeral port, calls itself, and shuts down, so the
whole example is deterministic.

```vela
include vela.core.http as http;
include vela.core.console as console;
include vela.core.text as text;

fn main() -> Int {
    let server = http.create_server("127.0.0.1", 0);
    http.get(server, "/health", fn() -> Text {
        return "{\"ok\":true}";
    });
    http.post_with_headers(server, "/secure", fn(body: Text, headers: Text) -> Text {
        if text.contains(headers, "Authorization: Bearer dev-secret") {
            return "{\"granted\":true}";
        }
        return "{\"granted\":false}";
    });
    let port = http.start(server);
    console.write_line(http.client_get("127.0.0.1", port, "/health"));
    let denied = http.request_post_detailed(
        $"http://127.0.0.1:{port}/secure", "{}", "", 5000);
    console.write_line(denied.body);
    http.stop(server);
    return 0;
}
```

Output:

```text
{"ok":true}
{"granted":false}
```

What to notice:

- `post_with_headers` handlers receive `(body, headers)` with one
  `Name: Value` pair per line — enough to implement bearer checks, API keys,
  or signature verification in Vela code.
- A handler that throws answers `{"error":"internal_error"}` with HTTP 500;
  exception messages never reach clients.
- `request_post_detailed` returns status, body, headers, and the final URL
  after redirects; credential headers are not forwarded across origins.

Swap `http.start` + self-call for `http.run(server)` to serve until Ctrl+C.

Next: [a concurrent pipeline](/examples/concurrent-pipeline).
