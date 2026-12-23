# vela.std.http

Small HTTP/1.1 requests **without TLS**, for services in your own network. For `https`, redirects or large answers, use
`vela.core.http`, which is part of Vela.

```vela
include vela.std.http as http;
include vela.concurrent as concurrent;

async fn main() -> Int {
    let cancellation = concurrent.create();
    print(await http.get("127.0.0.1", 8080, "/health", cancellation));
    return 0;
}
```

| Function | Result |
| --- | --- |
| `http.get(host, port, path, cancellation)` | The whole answer as text, with its headers |
| `http.get_with_headers(host, port, path, headers, cancellation)` | The same, with your own request headers |
| `http.post(host, port, path, body, content_type, cancellation)` | The answer to a text body |
| `http.compact_json(payload)` | JSON without spaces |

An answer has at most 1 MiB, and a connection must open in 5 seconds.

The host and the content type cannot have line breaks, and the path cannot have line breaks or spaces: write `%20` for a
space. The functions raise `VelaAssertionException` before they connect. `headers` is sent as it is, so do not join
values that somebody else writes.
