---
title: Examples
description: Complete Vela programs ordered from simple to complex, each runnable as shown.
---

# Examples

For the development compiler, start with the [end-to-end checks](/overview/support), [multi-file inventory CLI](/overview/modulos) or [Tasks REST API](/overview/tareas).

Every program on these pages is complete: save it as shown (or scaffold it
with `vela new`) and run it with `vela run`. They are ordered from simple to
complex, and each one names the repo example it is distilled from.

## Beginner

| Example | What it teaches |
| --- | --- |
| [Hello and control flow](/examples/hello-control-flow) | Variables, loops, `switch`, recursion |
| [Records, enums and match](/examples/records-enums-match) | Records, enums with data, `Option`/`Result`, exhaustive `match` |
| [Advanced collections](/examples/advanced-collections) | `OrderedMap`, `MultiMap`, `LruCache`, `Trie`, and `UnionFind` with deterministic ordering |
| [JSON file report](/examples/json-file-report) | File I/O, JSON access, classes with primary constructors |

## Intermediate

| Example | What it teaches |
| --- | --- |
| [SQLite notes (parameterized)](/examples/sqlite-notes) | SQLite with bound `$1…$n` parameters; an injection payload stored as data |
| [REST API with an authorized route](/examples/rest-api) | Kestrel routes, header-aware handlers, the loopback client |
| [Swagger-enabled API](/examples/swagger-api) | Offline Swagger UI, OpenAPI descriptions, examples, and Bearer metadata |
| [Concurrent pipeline](/examples/concurrent-pipeline) | Channels, task groups, mutexes, cancellation |

## Advanced

| Example | What it teaches |
| --- | --- |
| [Publish and consume a package](/examples/package-flow) | Search/add/update/remove against a source-library registry |
| [Desktop GUI form](/examples/gui-form) | Avalonia-backed forms and the headless smoke mode |
| [Dependency injection composition root](/examples/dependency-injection) | Singleton/scoped/transient lifetimes, constructor injection, scopes, and keyed services |
| [GUI workspace](/examples/gui-workspace) | Panels, tabs, a TreeView, timers, and composed Avalonia layouts |
| [Native library + C caller](/examples/native-library) | `public ffi fn`, shared-library build, calling from C |
| [Debug a stopped program](/examples/debug-session) | Breakpoints, variable inspection, and safe evaluation with `vela-dap` |

The repository's `examples/` directory contains more single-file programs
(TCP echo, attributes, contracts, generics, the full GUI studio) — see the
[example gallery](/getting-started/examples).
