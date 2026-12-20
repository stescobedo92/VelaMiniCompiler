---
title: Core modules
description: Opt-in vela.core.* surfaces and the runtime adapter each import pulls into a generated program.
---

# Core modules

For the compiler on `master`, see the [development examples and their limits](/overview/development#language).

| Module | Purpose |
| --- | --- |
| `vela.core` | Built-in language operations and the small default runtime |
| `vela.core.console` | stdout/stderr writes and color support |
| `vela.core.io` / `env` / `system` | Files, environment, bounded process execution |
| `vela.core.json` / `text` / `encoding` / `crypto` | Data conversion, hashing, constant-time comparison, random hex |
| `vela.core.math` / `time` / `random` | Numeric, clock, and random helpers |
| `vela.core.tcp` | Bounded plaintext TCP |
| `vela.core.gui` | Avalonia desktop forms, controls, containers, tabs, trees, dialogs, clipboard, timers, dispatch |
| `vela.core.http` | Kestrel REST hosting, TLS-capable detailed/streaming client, Swagger UI and OpenAPI |
| `vela.core.graphql` | GraphQL schemas mounted on the HTTP host |
| `vela.core.grpc` | Unary gRPC hosting and clients |
| `vela.core.di` | Microsoft DI-style service collection/provider, constructor injection, scopes, keyed services |
| `vela.core.sqlite` / `postgres` | Databases, parameterized commands, directory migrations |
| `vela.concurrent` | Cancellation, mutexes, reader/writer locks, `sleep_async`, and task groups; use `Channel<T>` for typed queues |

Importing `gui`, `http`/`graphql`, `grpc`, `sqlite`, or `postgres` pulls the matching adapter project into the generated `.csproj`. `vela.core.di` lives in the base Vela runtime and uses compiler-generated typed factories—no reflection-based activation or extra adapter project.

## HTTP and Swagger essentials

```vela
http.use_swagger(server, "Orders API", "v1", "Order operations.");
http.describe(server, "GET", "/health", "Health", "Checks health.", "System", "", "{}", false);
```

Swagger serves `/swagger`, `/swagger/index.html`, and `/swagger/v1/swagger.json`. See [OpenAPI and Swagger](/guides/swagger).

## DI essentials

```vela
let services = di.create_collection();
di.add_singleton<IClock, SystemClock>(services);
di.add_scoped<RequestContext>(services);
let provider = di.build_provider(services, true);
```

Registration is explicit and generic. Resolution uses `get_required`, `try_get`, `get_all`, and keyed variants. See [Dependency injection](/guides/dependency-injection).

## GUI essentials

```vela
let tabs = gui.add_tabs(form, 0, 0, 680, 380);
let page = gui.add_panel(form, "column", 8, 0, 0, 640, 300);
gui.tabs_add(tabs, "Main", page);
```

Panels, group boxes, tabs, and trees are `GuiControl` handles. Use `panel_add` to compose them. See [Desktop GUI](/guides/gui).
