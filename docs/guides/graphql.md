---
title: GraphQL
description: Build a typed GraphQL API with queries, mutations, subscriptions, batches and limits.
---

# GraphQL

Declare your data as Vela records and enums, and connect functions to fields. The compiler derives the GraphQL schema from those types and checks every function against it.

::: info Since Vela 0.8.0
Typed fields need Vela 0.8.0 or later. Version 0.7.0 supports only [fields that return JSON text](#json) and a small part of the query syntax.
:::

## Answer a typed query {#start}

```sh
vela run examples/api-graphql.vela
```

<<< @/../examples/api-graphql.vela

```json
{"data":{"orders":[{"id":1,"note":"Call first"}]}}
```

`gql.query<Search, List<Order>>` names the arguments first and the result last. Each field of `Search` becomes an argument, and an optional field becomes an optional argument. The response contains only the fields that the client selected, in the order of the request.

## Add fields {#fields}

| Operation | Handler | Use |
| --- | --- | --- |
| `gql.query<R>`, `gql.query<Args, R>` | `fn() -> R`, `fn(args: Args) -> R` | Read data |
| `gql.mutation<R>`, `gql.mutation<Args, R>` | Same as a query | Change data. Mutations of one request run in order. |
| `gql.field<Parent, R>`, `gql.field<Parent, Args, R>` | `fn(parent: Parent) -> R` | Compute a field for one record |
| `gql.batch<Parent, R>`, `gql.batch<Parent, Args, R>` | `fn(parents: List<Parent>) -> List<R>` | Load a field for many records at once |
| `gql.subscription<R>`, `gql.subscription<Args, R>` | `fn() -> Channel<R>` | Send events |

The first argument of each call is the schema and the second is the field name. A fourth text argument describes the field. A handler can also:

- receive the `HttpRequest` as its last parameter, for example to read a header
- return `Result<R, Text>`, where `err` becomes an error that the client can read
- be `async`

Add every field before you mount the schema or run a query. A schema needs at least one query.

## Know how types are translated {#types}

| Vela | GraphQL |
| --- | --- |
| `Int`, `Bool`, `Text` | `Int`, `Boolean`, `String` |
| `Float`, `Double` | `Float` |
| `Uuid` | `ID` |
| `UInt`, `Long`, `Decimal`, `Date`, `Bytes` | A scalar with the same name |
| `List<T>` | `[T!]!` |
| `T?` | A nullable `T` |
| `record` | An object, or an input object named `…Input` when it is an argument |
| `enum` without data | An enum |
| `enum` whose variants each hold one different record | A union |

Documentation comments and `@deprecated` appear in the schema. `Page<Order>` is named `PageOfOrder`. The compiler reports `VEL3051` for a type or name that GraphQL cannot represent, and [`@required` and `@max_length`](../examples/data-formats#yaml) also check the arguments.

## Run a complete API {#books}

The `examples/packages/books-graphql` package stores books in SQLite. It has pages, a search that returns a union, a protected mutation and a subscription.

::: code-group

<<< @/../examples/packages/books-graphql/src/web/schema.vela [schema.vela]

<<< @/../examples/packages/books-graphql/src/data/catalog.vela [catalog.vela]

<<< @/../examples/packages/books-graphql/src/domain/models.vela [models.vela]

<<< @/../examples/packages/books-graphql/src/web/news.vela [news.vela]

<<< @/../examples/packages/books-graphql/src/main.vela [main.vela]

:::

Run the tests, then start the server from the package directory.

::: code-group

```powershell [PowerShell]
Set-Location examples/packages/books-graphql
vela test .
$env:BOOKS_API_KEY = "secret"
vela run .
```

```sh [sh]
cd examples/packages/books-graphql
vela test .
BOOKS_API_KEY=secret vela run .
```

:::

In another terminal, request a page of books with their authors.

```sh
curl http://127.0.0.1:8082/graphql -H "Content-Type: application/json" \
  -d '{"query":"{ books(first: 2) { items { title author { name } } next } }"}'
```

```json
{"data":{"books":{"items":[{"title":"Notes","author":{"name":"Ada Lovelace"}},{"title":"Compilers","author":{"name":"Grace Hopper"}}],"next":2}}}
```

`vela run . -- --sdl` prints the schema for a client generator. You can also open the address in a GraphQL client, because introspection is active.

## Avoid one query per row {#batch}

A `gql.field` that reads the database runs once for each parent. For 50 books that means 50 statements. `gql.batch` receives all the parents of a level in one call. `authors_of` in the example reads every author with a single statement.

Return one result for each parent, in the same order. If the number differs, the field fails.

## Report errors {#errors}

An `err` result reaches the client with its location and path. This is the answer to `add_book` without a key.

```json
{"data":null,"errors":[{"message":"Send a valid key in 'X-Api-Key'.","locations":[{"line":1,"column":12}],"path":["add_book"]}]}
```

A failed field becomes null at the nearest optional field, so declare a field as `T?` when the rest of the response is useful without it. An exception reaches the client only as `The field could not be resolved.` Use `gql.on_error` to record the original message on the server.

## Send events {#subscriptions}

A subscription returns a `Channel`. The server sends each value as a [server-sent event](https://html.spec.whatwg.org/multipage/server-sent-events.html).

```sh
curl -N -H "Accept: text/event-stream" \
  "http://127.0.0.1:8082/graphql?query=subscription%7Bbook_added%7Btitle%7D%7D"
```

Add a book from another terminal.

```sh
curl http://127.0.0.1:8082/graphql -H "Content-Type: application/json" -H "X-Api-Key: secret" \
  -d '{"query":"mutation { add_book(author_id: 1, title: \"Engines\", stock: 1) { id } }"}'
```

The first terminal prints the event.

```text
event: next
data: {"data":{"book_added":{"title":"Engines"}}}
```

The server closes the channel when the client disconnects, when you close it yourself, or when the server stops. Send with `try_send`, as `news.vela` does, so that a slow client does not hold back the others.

## Protect a public API {#limits}

| Limit | Default | Change it with |
| --- | --- | --- |
| Levels of fields | 20 | `gql.limits(schema, levels, fields, items)` |
| Fields in all the operations of a document, after expanding fragments | 2,000 | `gql.limits` |
| List items in a response | 100,000 | `gql.limits` |
| Size of a response | 102,400,000 bytes | `gql.limits`: 1,024 bytes for each item, and at least 16 MiB |
| Size of the arguments that the fields read | 1 MiB plus 10 times the size of the document and its variables | `gql.limits`: each field over 2,048 adds 512 bytes |
| Nesting of the document text | 64 | Fixed |
| Characters of a name, such as an alias | 256 | Fixed |
| Request body | The limit of the server | `http.set_max_body(server, bytes)` |

- Check permissions inside the handler, or for the whole endpoint with `http.middleware`. An alias can request the same field several times.
- An argument counts each time that a field reads it, also through a variable or a fragment. A request over this limit is refused before any field runs. The arguments written in the document must also meet it without counting the variables, with all its operations and the fields that `@skip` removes. In a subscription, each event reads the arguments of the nested fields again.
- Call `gql.introspection(schema, false)` to hide the schema from clients.
- Limit the size of each page in the handler, as `find` does in the example. The size of a response is checked while it is written, after its handlers run, so that limit does not reduce what they read or keep in memory.
- Add TLS, authentication and [rate limits](../overview/development#web) as for any other route.

## Know the HTTP rules {#http}

The endpoint follows [GraphQL over HTTP](https://graphql.github.io/graphql-over-http/draft/).

| Request | Result |
| --- | --- |
| `POST` with `application/json` | Any operation |
| `GET` with `query`, `variables` and `operationName` | Queries and subscriptions. A mutation returns 405. |
| Another content type | 415 |
| A body that is not JSON | 400 |
| An invalid document | 200, or 400 if the client accepts `application/graphql-response+json` |
| A subscription without `Accept: text/event-stream` | 406 |

The JSON content type is required because a browser cannot send it to another site without permission, which prevents forged requests.

## Test without a server {#test}

`gql.execute(schema, document)` returns the response as text. A third argument holds the variables as JSON.

```vela
assert gql.execute(schema, "{ books(availability: SoldOut) { items { id } } }")
    == "{\"data\":{\"books\":{\"items\":[{\"id\":2}]}}}";
```

## Return JSON text {#json}

Without type arguments, `gql.query`, `gql.query_args` and `gql.mutation` accept handlers that return JSON text. The field has the scalar type `JSON`, so clients cannot select its parts. Use this form only for data whose shape you do not know in advance.

```vela
gql.query(schema, "hello", fn() -> Text { return "\"world\""; });
```

## Current limits {#pending}

- Interfaces and custom directives are not available. Use a union for a field that returns different records.
- One request contains one document. Batches of requests, file uploads, `@defer`, persisted queries and WebSocket subscriptions are not available.
