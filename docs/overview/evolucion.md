---
title: "Compiler roadmap"
description: "Changes since Vela 0.5.0, implementation limits and acceptance criteria for future compiler work."
---

# Compiler roadmap

Track changes from [v0.5.0](https://github.com/stescobedo92/VelaMiniCompiler/tree/v0.5.0) to [master](https://github.com/stescobedo92/VelaMiniCompiler/compare/v0.5.0...master). Version numbers below are planning targets. Release dates, compatibility and installer versions remain open.

## Changes available in development {#cambios-disponibles-en-el-codigo-de-desarrollo}
| Area | Change | How to verify |
| --- | --- | --- |
| Files | Recursive discovery under `src/` and `tests/`, separate parsing and original file and line diagnostics | [Inventory](./modulos) and [package tests](https://github.com/stescobedo92/VelaMiniCompiler/blob/master/tests/Vela.Backend.Tests/ProjectTests.cs) |
| Modules | A semantic index before emission, per-file aliases for local modules, function scopes, visibility and cycle detection | Two modules may declare the same function name. Calling a private function from another file fails. |
| Compile time | Syntax caching in watch sessions and binary search for source positions | `vela test . --watch` and the syntax reuse test with a changed symbol |
| Tools | `doctor`, `workspace check`, `workspace test`, `workspace build` and `publish` as an alias for `build` | [Two projects in a workspace](./modulos#verificar-varios-proyectos) |
| HTTP | `http.route`, `HttpRequest`, `http.response`, `http.created`, route and query parameters, headers and empty responses | [CRUD API](./tareas) and [routing tests](https://github.com/stescobedo92/VelaMiniCompiler/blob/master/tests/Vela.Http.Runtime.Tests/RequestRouteTests.cs) |
| JSON | Generated metadata for flat records, strict reading and `@required` and `@max_length` on text fields | [Input records](./tareas#contratos-de-entrada-y-salida) |
| OpenAPI | Record and array schemas, declared statuses, JSON examples, path parameters, integer queries and formatted live responses | [Try Swagger](./support#swagger) and inspect `GET /swagger/v1/swagger.json` |
| Data | `query_one<T>`, `begin`, `commit` and `rollback` in SQLite and PostgreSQL. Closing releases a pending transaction. | [Tests on both engines](./support#transactions) |
| Distribution | Signed catalog and adapter projects in the staged SDK. The publisher reports the effective mode. | `vela doctor`, an API build and [deployment checks](./produccion) |

## Current limits {#limites-de-las-nuevas-interfaces}
- Module name resolution covers functions. Types and constants share a namespace. Each workspace member has its own lockfile.
- `http.route` supports `GET`, `POST`, `PUT`, `PATCH` and `DELETE` with literal segments or required parameters such as `{id}`. Its handlers are synchronous. `http.created` requires an encoded local path. Existing `Text` routes keep their contract.
- JSON fields support `Text`, `Bool`, `Int`, `UInt`, `Long`, `Float`, `Double` and `Decimal`. Record validation happens during deserialization. A validation failure returns `None`. Direct construction bypasses these checks.
- Query arguments are still `List<Text>`. Row shape is checked at runtime. Use a query that returns at most one row for `query_one<T>`. Transactions are per connection and cannot nest. Run migrations first. Rolling back a transaction leaves applied migrations in place.
- Adapter builds need separate verification on each system, database and target. Review the [evidence](./produccion) for the configurations tested.

## Proposed milestones and acceptance criteria {#plan-de-trabajo-y-criterio-de-cierre}
| Target | Progress and remaining work | Evidence needed |
| --- | --- | --- |
| 0.6 · Projects | Multi-file compilation works. Complete type scopes, member visibility, incremental dependency analysis and editor parity. | Cross-file navigation and rename tests, transitive invalidation and large-project measurements. |
| 0.7 · Web | Routes, responses and contracts cover the cases above. Add declarative controllers, asynchronous middleware, JWT authentication, roles, CORS, rate limiting, configurable TLS and WebSockets. | Authorization, cancellation, error, concurrency, interoperability and load tests. |
| 0.8 · Data | Single-row typed reads and transactions work. Add typed parameters, typed multi-row results, provider-specific async I/O, reversible migrations, a query builder and more engines. | Real-engine integration, concurrency, retry, rollback and recovery tests. |
| 0.9 · Architecture | The module index handles part of name resolution. Separate remaining semantic analysis from emission and define high- and mid-level intermediate representations (HIR and MIR). | Execution and publish equivalence tests plus reproducible optimization measurements. |
| 1.0 · Stability | Versioned specification, compatibility guarantees, conformance suite, dependency auditing, automatic fixes, SDK updates, profiling, benchmarks and parallel tests. | Version matrix, regression tests, migrations and documented support criteria. |
| 1.1 · Interoperability | A limited C ABI exists. Expand native interoperability and design NuGet consumption from Vela. | Tests with real consumers and resource ownership contracts. |
| 1.2 · Language and libraries | Byte types, dates, UUIDs, memory views, SIMD, record methods, generic constraints and libraries for streams, compression, regular expressions, CSV, XML and YAML. | Per-type specifications, edge cases, performance and cross-platform tests. |
| 1.3 · Targets | WebAssembly is experimental. Extend adapter AOT coverage and verify platform targets. | Executables tested on target with recorded size and timings. |
| 2.0 · Systems | An LLVM backend and an ownership and borrowing model are under evaluation. | Prototypes, semantic decisions and memory safety tests before offering guarantees. |

## Follow development {#donde-seguir-los-cambios}
See the [changelog](/release/changelog), [CI results](https://github.com/stescobedo92/VelaMiniCompiler/actions/workflows/ci.yml) and [release examples](/examples/). The site imports runnable project files at build time. Changes to those samples trigger a GitHub Pages rebuild.
