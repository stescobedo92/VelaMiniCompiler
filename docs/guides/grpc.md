---
title: gRPC
description: Build typed gRPC services and clients with streams, deadlines, authentication and TLS.
---

# gRPC

Declare your messages as Vela records and enums, and connect functions to methods. The compiler derives the Protobuf format from those types, so you do not write or compile a `.proto` file. Programs in other languages call the same service with [the contract that Vela prints](#proto).

::: info After Vela 0.7.0
Typed methods need a CLI built from the current source. Version 0.7.0 supports only [methods that exchange text](#text).
:::

## Call a typed method {#start}

```sh
vela run examples/api-grpc.vela
```

<<< @/../examples/api-grpc.vela

```text
Hello Ada
```

`grpc.unary<HelloRequest, HelloReply>` names the request first and the response last. The method is always a literal `package.Service/Method`.

## Choose the kind of method {#methods}

| Server | Handler | Use |
| --- | --- | --- |
| `grpc.unary<Req, Res>` | `fn(request: Req) -> Res` | One request and one response |
| `grpc.server_stream<Req, Res>` | `async fn(request: Req, replies: Channel<Res>) -> Void` | Many responses, such as a feed of changes |
| `grpc.client_stream<Req, Res>` | `async fn(requests: Channel<Req>) -> Res` | Many requests, such as an upload |
| `grpc.duplex<Req, Res>` | `async fn(requests: Channel<Req>, replies: Channel<Res>) -> Void` | Both directions at the same time |

A handler can also:

- receive a `GrpcCall` as its last parameter
- return an error. Use `Result<Res, GrpcError>` where the table shows `Res`, and `GrpcError?` where it shows `Void`.
- be `async` in a unary method

Read requests with `await requests.next_async(call.cancellation)`, which returns nothing at the end of the stream. Send replies with `await replies.send_async(value, call.cancellation)`, which waits for a slow client. When the client leaves or its deadline passes, `call.cancellation` stops both.

## Know how types are translated {#types}

| Vela | Protobuf |
| --- | --- |
| `Bool`, `Float`, `Double`, `Bytes`, `Text` | `bool`, `float`, `double`, `bytes`, `string` |
| `Int`, `UInt`, `Long` | `int32`, `uint32`, `int64` |
| `Uuid`, `Date`, `Decimal` | `string` |
| `List<T>` | `repeated T` |
| `HashMap<K, V>` with `Int`, `UInt`, `Long`, `Bool` or `Text` keys | `map<K, V>` |
| `T?` | `optional T` |
| `record` | A message |
| `enum` without data | An enum. `Status.InProgress` is named `STATUS_IN_PROGRESS`. |
| `enum` with at most one value in each variant | A message with a `oneof` |

`Page<Order>` is named `PageOfOrder`. The compiler reports `VEL3052` for a type or name that Protobuf cannot represent. That includes two names that differ in Vela and become the same in Protobuf or in its JSON format, such as `userId` and `user_id`. [`@required` and `@max_length`](../examples/data-formats#yaml) also check each message that arrives, and a message that breaks them returns `INVALID_ARGUMENT`.

## Keep old clients working {#numbers}

Protobuf identifies a field by its number. Without `@number`, fields count from 1 in the order of the record, so moving or removing one changes the format. Write the numbers before you publish a service.

```vela
record Product {
    @number(1) code: Text;
    @number(3) units: Int;
}
```

- Give a number to every field of the record, or to none.
- Add a field with a new number at any time. Old programs ignore it.
- Never use the number of a removed field again.
- Add the new variants of an enum at the end, because they always count in order. A Vela program that receives a variant it does not know rejects the message.

## Run a complete service {#inventory}

The `examples/packages/inventory-grpc` package keeps the stock of a shop in SQLite. It has the lookup and reservation of a product, an upload, a feed of changes, authentication, a health check and a client.

::: code-group

<<< @/../examples/packages/inventory-grpc/src/rpc/service.vela [service.vela]

<<< @/../examples/packages/inventory-grpc/src/rpc/client.vela [client.vela]

<<< @/../examples/packages/inventory-grpc/src/domain/models.vela [models.vela]

<<< @/../examples/packages/inventory-grpc/src/rpc/changes.vela [changes.vela]

<<< @/../examples/packages/inventory-grpc/src/data/store.vela [store.vela]

<<< @/../examples/packages/inventory-grpc/src/main.vela [main.vela]

<<< @/../examples/packages/inventory-grpc/tests/inventory.vela [tests/inventory.vela]

:::

Run the tests, then start the server from the package directory.

::: code-group

```powershell [PowerShell]
Set-Location examples/packages/inventory-grpc
vela test .
$env:INVENTORY_KEY = "secret"
vela run .
```

```sh [sh]
cd examples/packages/inventory-grpc
vela test .
export INVENTORY_KEY=secret
vela run .
```

:::

In a second terminal, set the same key and run `vela run . -- watch coffee`. In a third one, run `vela run . -- reserve coffee`. The second terminal prints each change.

```text
Coffee, 1 kg, 20 units
Coffee, 1 kg, 19 units
```

## Call a service {#client}

`grpc.connect` prepares a client, and the first call opens the connection. Create one client and share it, because a connection carries many calls at the same time.

| Function | Result |
| --- | --- |
| `grpc.call_async<Req, Res>(client, method, request)` | `Future<Result<Res, GrpcError>>` |
| `grpc.read<Req, Res>(client, method, request)` | A stream that sends one request and reads many responses |
| `grpc.open<Req, Res>(client, method)` | A stream that sends many requests |

All three accept `timeout_ms` and `headers`, a `HashMap<Text, Text>`. `call_async` waits 30 seconds at most unless you change it. A stream has no limit unless you set one. With `timeout_ms: 0` a call waits without a limit, and a negative number means that the time has already passed.

A header needs an ASCII name and value. Encode other text, for example as Base64. A header that is not valid, or that belongs to the protocol, ends its own call with `INVALID_ARGUMENT`.

| Stream method | Use |
| --- | --- |
| `await stream.send_async(request)` | Returns `false` when the call has ended, because the server has already answered, has stopped or cannot be reached. Stop sending and read the result. |
| `await stream.finish_async()` | Tells the server that no more requests follow |
| `await stream.next_async()` | Returns the next response, `ok` with nothing at the end, or an error. Check `has_value` before you read `value`. |
| `stream.cancel()` | Ends the call |

Read a stream to its end or cancel it. Otherwise the call stays open.

## Report errors {#errors}

`grpc.error(code, message)` creates an error with one of the [standard gRPC codes](https://grpc.io/docs/guides/status-codes/), such as `NOT_FOUND`. The client reads `error.code` and `error.message`.

An exception in a handler reaches the client only as `INTERNAL`, without its message. Use `grpc.on_error` to record the original message on the server. It also receives the replies that cannot be sent, such as one with more than 100 nested messages.

The client adds some errors of its own: `UNAVAILABLE` when it cannot reach the server, `DEADLINE_EXCEEDED` when the time passes, `CANCELLED` after `grpc.close`, and `INTERNAL` when it cannot read a reply.

## Protect a public service {#security}

```vela
grpc.before(server, fn(call: GrpcCall) -> GrpcError? {
    if crypto.constant_time_equals(grpc.header(call, "authorization"), "Bearer " + key) {
        return none<GrpcError>();
    }
    return some<GrpcError>(grpc.error("UNAUTHENTICATED", "Send a valid key."));
});
```

- `grpc.before` runs before every method except the health check. Use `grpc.before_async` for a check that waits, for example for a database. `call.method` and `call.peer` name the method and the address of the client.
- `grpc.use_tls(server, "server.pfx", password)` encrypts the connection. Without it, everyone on the network can read the messages and the keys.
- A client uses `https://` to require TLS. For a certificate of your own authority, use `grpc.connect_tls("https://10.0.0.5:8083", "authority.cer")`, which trusts only that authority.
- A message can have 4 MiB at most. Change it with `grpc.set_max_message(server, bytes)`. A message with a great number of tiny parts reaches a limit of memory before that size.
- A stream keeps up to 16 messages for a handler or a client that is busy, and fewer when they are large. A message of more than 256 KB in memory waits alone.
- After 30 seconds without traffic, the server asks whether a client is still there. Without an answer in 20 seconds, it closes the connection and cancels its calls.

`grpc.health(server)` adds the [standard health service](https://grpc.io/docs/guides/health-checking/), which Kubernetes and load balancers can query without a key. `grpc.set_health(server, "inventory.v1.Inventory", false)` reports one service as not available.

## Use the service from another language {#proto}

`grpc.proto(server, "inventory.v1")` returns the contract of a package. The example prints it with `vela run . -- --proto`.

```protobuf
syntax = "proto3";

package inventory.v1;

service Inventory {
  rpc Get(ProductCode) returns (Product);
  rpc Reserve(Reservation) returns (Product);
  rpc Receive(stream Product) returns (ImportResult);
  rpc Watch(ProductCode) returns (stream Product);
}
```

Save it as `inventory.proto` and generate a client with the tools of your language. Documentation comments and `@deprecated` appear in the file.

## Test a service {#test}

Start the server on port `0` inside the test, and connect a client to the port that `grpc.start` returns. The tests of the inventory use a database in memory, so they run without preparation.

## Exchange text {#text}

`grpc.map` and `grpc.client_call` send text through one shared method, `vela.rpc.VelaRpc/Call`, which receives the name of the method and a body. Programs written for Vela 0.7.0 keep working. Use typed methods for new services.

<<< @/../src/Vela.Grpc.Runtime/Protos/vela_rpc.proto{text}

## Current limits {#pending}

- Vela does not read `.proto` files. To call an existing service, declare records with the same numbers.
- Server reflection, automatic retries, client certificates and the `Watch` method of the health service are not available.
- `gRPC-Web` is not available, so a browser cannot call the service directly. Use [HTTP](./rest) or [GraphQL](./graphql).
