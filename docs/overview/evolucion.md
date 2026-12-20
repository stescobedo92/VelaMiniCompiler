---
title: "Compiler roadmap"
description: "Changes since Vela 0.5.0, implementation limits and acceptance criteria for future compiler work."
---

# Compiler roadmap

Track changes from [v0.5.0](https://github.com/stescobedo92/VelaMiniCompiler/tree/v0.5.0) to [master](https://github.com/stescobedo92/VelaMiniCompiler/compare/v0.5.0...master). Version numbers below are planning targets. Release dates, compatibility and installer versions remain open.

## Changes available in development {#cambios-disponibles-en-el-codigo-de-desarrollo}

The [development examples](./development) run from the checkout. ✅ indicates a repeatable check for that specific case. 🟡 identifies a current limit. ⬜ marks a remaining acceptance criterion.

| Feature | Verified behavior | Current limit |
| --- | --- | --- |
| Visibility | ✅ [Types, fields, methods and modules](./development#projects) | 🟡 Type and constant names remain unique across a compilation. |
| Incremental compilation | ✅ Syntax caching and transitive invalidation of simple functions | 🟡 Some changes trigger full analysis. |
| Editor | ✅ Definition, references and cross-file rename within a package | 🟡 Further refactoring and external dependencies need wider coverage. |
| JSON | ✅ [Nested lists and records](./development#data) with validation and OpenAPI schemas | 🟡 Cycles, optional fields and generic records remain unsupported. |
| SQL | ✅ Record parameters, single and multiple rows, filters, transactions and reversible migrations | 🟡 SQL text and the actual schema are checked at runtime. |
| Native AOT | ✅ [SQLite and the HTTP API on Windows x64](./development#aot) | 🟡 Other adapters such as gRPC and PostgreSQL still need the runtime. |
| C and C++ | ✅ [C header, native object and C++ caller](./development#portable) | 🟡 The new portable ABI exchanges 32-bit integers. |
| WebAssembly | ✅ Import-free module with 1,000 results and two overflow traps verified in Node.js | 🟡 The portable target remains experimental. |

## Current limits {#limites-de-las-nuevas-interfaces}

The tests cover specific cases listed in the [production report](./produccion). Version names are planning targets. Measure your own program with `vela bench` and `vela profile` using the [measurement procedure](./development#metrics).

## Proposed milestones and acceptance criteria {#plan-de-trabajo-y-criterio-de-cierre}

| Target | Available implementation | Remaining acceptance criteria |
| --- | --- | --- |
| 0.6 · Projects | ✅ [Modules, members, editor and cache](./development#projects) | ⬜ Type namespaces, external dependencies and measurements on large repositories. |
| 0.7 · Web | ✅ [Controllers, sync and async filters, async routes, JWT, roles, CORS, throttling, TLS and WebSockets](./development#web) | ⬜ Resource policies, key rotation, sustained load and cancellation tests. |
| 0.8 · Data | ✅ [SQLite, PostgreSQL and DuckDB](./development#data), typed queries and equality filters. Reversible SQLite and PostgreSQL migrations. | ⬜ Schema-aware SQL checking, joins and ranges in the builder, async I/O and concurrent recovery. |
| 0.9 · Architecture | ✅ [Typed HIR, MIR and constant folding](./development#portable) for integers | ⬜ Separate semantics from emission for all constructs and compare both backends. |
| 1.0 · Stability | ✅ Portable subset grammar, compatibility tests, audit, [profiling and benchmarks](./development#metrics) | ⬜ Complete specification, version compatibility matrix, per-function profiles and CI performance thresholds. |
| 1.1 · Interoperability | ✅ [Exact NuGet references](./development#nuget), static calls and object files for C/C++ | ⬜ Lock transitive dependencies and expand signatures, structures and ownership rules for FFI. |
| 1.2 · Language | ✅ [UUID, dates, bytes, SIMD, streams, XML and regex](./development#language), record methods and flat YAML | ⬜ Broader formats, vector operations and asynchronous streams. |
| 1.3 · Targets | ✅ [Integer WebAssembly](./development#portable) and [Native AOT with HTTP and SQLite](./development#aot) | ⬜ Browser, WASI, adapter and platform validation before declaring stability. |
| 2.0 · Systems | ✅ Integer LLVM backend and [ownership evaluation](./development#ownership) with a closed-resource warning | ⬜ Control flow, memory, borrowing and lifetime checks across functions. |

## Follow development {#donde-seguir-los-cambios}
See the [changelog](/release/changelog), [CI results](https://github.com/stescobedo92/VelaMiniCompiler/actions/workflows/ci.yml) and [release examples](/examples/). The site imports runnable project files at build time. Changes to those samples trigger a GitHub Pages rebuild.
