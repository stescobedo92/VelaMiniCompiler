---
title: Changelog
description: What changed in each Vela release.
---

# Changelog

## Unreleased {#unreleased}

Types and constants belong to their module. [Two modules can declare the same name](../overview/modulos#type-namespaces), and `alias.Type` chooses one. An ambiguous name reports `VEL3050`.

The compiler [reuses the generated code of unchanged functions](../overview/development#body-cache) between commands in large packages.

On Linux and macOS the build cache moved from `/tmp/vela` to `~/.vela/build`, which other accounts cannot write to. Delete the old folder after upgrading. In a container without a writable home, set `VELA_BUILD_DIR`.

[GraphQL](../guides/graphql) now builds a typed schema from records and enums, with batches, subscriptions and limits. The endpoint accepts `POST` only as `application/json`, and hides the message of an exception from the client.

[gRPC](../guides/grpc) now uses typed messages from records and enums, with streams in both directions, a client, authentication, TLS and a health check. Vela prints the `.proto` contract for other languages. An exception in a `grpc.map` handler reaches the client without its message.

The name of a function is a typed value. Functions can return tuples, and a class parameter can have a name that C# reserves.

## 0.7.0

Use `vela new app` for desktop, WebAssembly and Android applications. The experimental `kernel` and `realtime` templates create Multiboot guests and bounded controllers. Review [target requirements and limits](../overview/platforms).

The [release guide](../overview/next) covers typed YAML, database contracts, resource loans, ABI compatibility and Native AOT. An explicit AOT request requires a native build. This release repairs incomplete run caches and updates YamlDotNet to 18.1.2.

## 0.6.0

[Run the examples](../overview/release-06) for checked SQL, atomic migration batches, asynchronous streams, profiling, NuGet locks and the LLVM, C/C++, WebAssembly and WASI targets. The [Tasks API](../overview/tareas) demonstrates HTTP, dependency injection, SQLite and Swagger. Check the [migration and deployment limits](../overview/evolucion) before upgrading.

## 0.5.0

- `OrderedMap`, `MultiMap`, `LruCache`, `Trie`, and `UnionFind`
- Swagger/OpenAPI in `vela.core.http`, enabled by default in the API template
- Microsoft DI-style `vela.core.di` with constructor injection, lifetimes, scopes, keyed services, validation, and disposal
- GUI layout panels, group boxes, tabs, TreeView, dialogs, clipboard, timers, dispatch, and styling
- `vela vet` linting, an interactive `vela repl`, and `vela test` discovery of
  standalone `*_test.vela` programs in unpackaged directories
- Expanded guides and runnable examples for every new surface

## 0.4.0

- Explicit registry trust, signed root rotation, rollback protection and cache
  reverification; unsigned development restores require `--allow-unsigned`.
- Authenticated, bounded, immutable package publication over HTTPS.
- Corrections for array null safety, optional/struct/result equality, catch
  bindings, JSON conversions, closed databases and handle lifecycle.
- LSP input validation and bounded frames; GraphQL string and JSON correctness.
- HTTP package ranges now match file registry resolution.

## 0.3.1

- ABI v2 ownership, task handles, Text/Decimal imports and C11 headers.
- SQLite/PostgreSQL adapters, capturing callbacks, package restore and gallery
  publication, and language-server foundations.

## 0.3.0

- Avalonia GUI expansion (layouts, menus, rich controls, typed callbacks)
- REST (`vela.core.http`), GraphQL (`vela.core.graphql`), gRPC (`vela.core.grpc`)
- Adapter staging for HTTP/gRPC runtimes
- Mintlify documentation site

## 0.2.0

- Desktop GUI foundation

## 0.1.0

- Initial public compiler release

See the root [`CHANGELOG.md`](https://github.com/stescobedo92/VelaMiniCompiler/blob/master/CHANGELOG.md) for the full list.
