---
title: "HTTP, GraphQL, gRPC and TCP"
description: "Run local clients and servers in a single process, resolve dependencies and compare response formats."
---

# HTTP, GraphQL, gRPC and TCP

Start at the [repository root](./#setup). The first four servers bind to `127.0.0.1` on port `0`. The OS chooses an available port, the client sends its request and the program stops the server. No second terminal is needed.

## Read health and echo a JSON body {#http}

~~~sh
vela run examples/api-rest.vela
vela run examples/api-swagger.vela
~~~

::: code-group

<<< @/../examples/api-rest.vela [api-rest.vela]

<<< @/../examples/api-swagger.vela [api-swagger.vela]

:::

The first program prints two responses in order. Change the value in the POST body and verify that the health response stays unchanged.

~~~json
{"ok":true}
~~~

~~~json
{"n":7}
~~~

The Swagger program fetches the OpenAPI document and the offline UI and prints their nonzero lengths. The annotation on `/orders` describes a bearer requirement. The handler only echoes the body. To enforce authorization use [request policies](./http-pipeline). To keep Swagger open, start [the Tasks API](../overview/tareas) and execute `GET /tareas` after creating a task.

## Compare GraphQL and unary gRPC {#rpc}

~~~sh
vela run examples/api-graphql.vela
vela run examples/api-grpc.vela
~~~

::: code-group

<<< @/../examples/api-graphql.vela [api-graphql.vela]

<<< @/../examples/api-grpc.vela [api-grpc.vela]

:::

| Transport | Request | Response |
| --- | --- | --- |
| GraphQL | `POST /graphql` ∙ `{"query":"{ orders(status: Open) { id note } }"}` | `{"data":{"orders":[{"id":1,"note":"Call first"}]}}` |
| gRPC | `hello.Greeter/SayHello` ∙ `Ada` | `{"message":"Hello Ada"}` |

The GraphQL program needs a CLI built from the current source. Its schema comes from the records and enums, and the client chooses the fields. Continue with [a complete GraphQL API](../guides/graphql#books). The [gRPC adapter](../guides/grpc) routes the text values `method` and `body` through one shared unary RPC. To call it from another language generate a client from the following protocol. In the gRPC handler, serialize the response instead of concatenating untrusted text into JSON.

<<< @/../src/Vela.Grpc.Runtime/Protos/vela_rpc.proto{text}

## Resolve services within one scope {#di}

~~~sh
vela run examples/dependency-injection.vela
~~~

<<< @/../examples/dependency-injection.vela

~~~text
Welcome
[2026-01-01] Hello, Ada!
True
~~~

The keyed text supplies the banner. The transient greeter uses a singleton clock. Both lookups of `RequestContext` use the same scope, so the equality check succeeds. Dispose the scope before the provider. See [how the API constructs its repository](../overview/tareas#inyeccion-de-dependencias-y-arranque) and [registration choices](../guides/dependency-injection).

## Connect to a local TCP service {#tcp}

Check both clients first. They expect separate listeners. The following Python 3 helper serves one local echo connection, then exits. Use a free loopback port 7007.

~~~sh
vela check examples/tcp-echo-client.vela
vela check examples/packages/vela-http-app
~~~

Save as `echo.py` and run `python echo.py` in one terminal. Run `vela run examples/tcp-echo-client.vela` in another.

~~~python
import socket

with socket.create_server(("127.0.0.1", 7007)) as server:
    server.settimeout(90)
    conn, _ = server.accept()
    with conn:
        conn.settimeout(5)
        payload = bytearray()
        while len(payload) < 16:
            chunk = conn.recv(16 - len(payload))
            if not chunk:
                raise EOFError("incomplete message")
            payload.extend(chunk)
        print(payload.decode("ascii"))
        conn.sendall(payload)
~~~

::: code-group

<<< @/../examples/tcp-echo-client.vela [tcp-echo-client.vela]

<<< @/../examples/packages/vela-http-app/vela.toml [vela.toml]

<<< @/../examples/packages/vela-http-app/src/main.vela [main.vela]

:::

Compare the random hex text on both sides. The Vela demo performs a single read. A general TCP protocol must handle partial reads. The third tab uses a different endpoint, a plaintext `GET /health` on port `8080`. Run `vela run examples/packages/vela-http-app` only with your own local HTTP service on that port. For HTTPS and detailed responses use [the core HTTP client](../guides/rest).
