---
title: "Compiler roadmap"
description: "Changes since Vela 0.5.0, implementation limits and acceptance criteria for future compiler work."
---

# Compiler roadmap

See the [0.6.0 walkthrough](./release-06) and the [changes since 0.5.0](https://github.com/stescobedo92/VelaMiniCompiler/compare/v0.5.0...v0.6.0). Rows below group related work. Milestone numbers are planning targets.

## Changes available in development {#cambios-disponibles-en-el-codigo-de-desarrollo}

The [development examples](./development) run from the checkout. ✅ indicates a repeatable check for that specific case. 🟡 identifies a current limit. ⬜ marks a remaining acceptance criterion.

| Feature | Verified behavior | Current limit |
| --- | --- | --- |
| Visibility | ✅ [Types, fields, methods and modules](./development#projects) | 🟡 Type and constant names remain unique across a compilation. |
| Incremental compilation | ✅ [External path dependencies and transitive invalidation](./release-06#build) | 🟡 Global declarations may require full analysis. |
| Editor | ✅ Definition, references and cross-file rename within a package | 🟡 Further refactoring and external dependencies need wider coverage. |
| JSON | ✅ [Nested lists and records](./development#data) with validation and OpenAPI schemas | 🟡 Cycles, optional fields and generic records remain unsupported. |
| SQL | ✅ [Schema-checked SQL, joins, aggregation and migration rollback](./release-06#sql) | 🟡 The declared schema can drift from the real database. |
| Native AOT | ✅ [HTTP, SQLite](./development#aot) and [YAML](./release-06#data) | 🟡 GUI, gRPC, PostgreSQL, DuckDB and NuGet still require a runtime. |
| C and C++ | ✅ [C17 and C++17 calling six scalar types and flat record wrappers](./release-06#portable) | 🟡 No shared heap ownership in the portable ABI. |
| WebAssembly | ✅ [1,000 inputs in Chrome and Node, WASI Preview 1 command](./release-06#wasm) | 🟡 Experimental allocation-free subset. |

## Current limits {#limites-de-las-nuevas-interfaces}

The tests cover specific cases listed in the [production report](./produccion). Version names are planning targets. Measure your own program with `vela bench` and `vela profile` using the [measurement procedure](./development#metrics).

## Proposed milestones and acceptance criteria {#plan-de-trabajo-y-criterio-de-cierre}

| Target | Available implementation | Remaining acceptance criteria |
| --- | --- | --- |
| 0.6 · Projects | ✅ [Dependency watching, invalidation and a 513-function benchmark](./release-06#build) | ⬜ Type namespaces and persistent per-declaration caching. |
| 0.7 · Web | ✅ [Controllers, sync and async filters, async routes, JWT, roles, CORS, throttling, TLS and WebSockets](./development#web) | ⬜ Resource policies, key rotation, sustained load and cancellation tests. |
| 0.8 · Data | ✅ [Three providers, schema checks, ranges, joins, grouping, async calls and atomic batches](./release-06#sql) | ⬜ Live schema comparison, dialect-specific grammar and distributed failover. |
| 0.9 · Architecture | ✅ [Separate portable type analysis, HIR, control-flow MIR, constant folding and LLVM](./release-06#portable) | ⬜ Share the semantic layer with the full managed backend. |
| 1.0 · Stability | ✅ [76 historical examples](./release-06#verify), dependency audit, [function profiles and an allocation budget](./release-06#build) | ⬜ Full normative language specification, binary compatibility and long-running performance baselines. |
| 1.1 · Interoperability | ✅ [Transitive NuGet locks](./release-06#lock), static calls and [C/C++ records](./release-06#portable) | ⬜ Callbacks, nested structures and cross-runtime ownership. |
| 1.2 · Language | ✅ [UUID, dates, bytes, XML, YAML, regex, SIMD and async streams](./release-06#data), record methods | ⬜ Document formats remain bounded. General typed YAML deserialization is open. |
| 1.3 · Targets | ✅ [Browser WebAssembly and WASI](./release-06#wasm), native HTTP, SQLite and YAML | ⬜ More browsers, adapters, platforms and stable ABI commitments. |
| 2.0 · Systems | ✅ [Checked LLVM control flow](./release-06#portable) and [stream lifetime checks through wrappers](./release-06#resources) | ⬜ Full-language LLVM, a memory model and verified moves, borrows and lifetimes. |

## Follow development {#donde-seguir-los-cambios}
See the [changelog](/release/changelog), [CI results](https://github.com/stescobedo92/VelaMiniCompiler/actions/workflows/ci.yml) and [release examples](/examples/). The site imports runnable project files at build time. Changes to those samples trigger a GitHub Pages rebuild.
