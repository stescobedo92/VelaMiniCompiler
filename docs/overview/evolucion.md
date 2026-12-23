---
title: "Compiler roadmap"
description: "Changes since Vela 0.5.0, implementation limits and acceptance criteria for future compiler work."
---

# Compiler roadmap

See the [0.7.0 walkthrough](./next) and [changes since 0.6.0](https://github.com/stescobedo92/VelaMiniCompiler/compare/v0.6.0...v0.7.0). The numbered milestones are planning targets.

## Features in Vela 0.7.0 {#cambios-disponibles-en-el-codigo-de-desarrollo}

The [development examples](./development) run from the checkout. ✅ indicates a repeatable check for that specific case. 🟡 identifies a current limit. ⬜ marks a remaining acceptance criterion.

| Feature | Verified behavior | Current limit |
| --- | --- | --- |
| Visibility | ✅ [Types, fields, methods and modules](./development#projects) | 🟡 0.7.0 requires unique type and constant names. [Module namespaces](./modulos#type-namespaces) are ready for the next version. |
| Incremental compilation | ✅ [External path dependencies and transitive invalidation](./release-06#build) | 🟡 In 0.7.0 global declarations may require full analysis. The [stored cache of function bodies](./development#body-cache) is ready for the next version. |
| Editor | ✅ Definition, references and cross-file rename within a package | 🟡 Further refactoring and external dependencies need wider coverage. |
| GraphQL | 🟡 0.7.0 returns JSON text for a small query syntax. The [typed schema with batches, subscriptions and limits](../guides/graphql) is ready for the next version. | 🟡 Interfaces, custom directives and WebSocket subscriptions remain unsupported. |
| gRPC | 🟡 0.7.0 exchanges text through one shared method. [Typed messages, four kinds of methods and a client](../guides/grpc) are ready for the next version. | 🟡 No `.proto` import, reflection, retries or client certificates. |
| JSON | ✅ [Nested lists and records](./development#data) with validation and OpenAPI schemas | 🟡 Cycles, optional fields and generic records remain unsupported. |
| SQL | ✅ [Live contracts for three providers and pre-write checks](./next#data) | 🟡 Indexes, foreign keys and defaults remain outside the comparison. |
| Native AOT | ✅ [HTTP, SQLite, PostgreSQL, gRPC, YAML, DuckDB, GUI and static NuGet calls](./next#adapters) | 🟡 Check trimming and native dependencies for each target and package. |
| C and C++ | ✅ [Persistent bindings, nested inputs and results and explicit release](./next#ffi) | ℹ️ The host must preserve the context of a callback. |
| WebAssembly | ✅ [Managed and AOT browser applications and portable WASI](./next#targets) | 🟡 Browser applications cannot use every host adapter. |
| Applications | ✅ [One source for the web, Android and the desktop](../guides/apps), with offline storage and tests (after 0.7.0) | 🟡 Forms, lists and pages. iOS and a run on an ARM64 phone remain open. |
| Kernel and drivers | ✅ [Multiboot, COM1, PS/2, PIT and VGA in QEMU](./platforms#kernel) | 🟡 One address space with polled devices. |
| Real time | ✅ [Bounded analysis and ATmega2560 simulation](./platforms#time) | 🟡 Physical deadlines depend on the board and clock. |

## Current limits {#limites-de-las-nuevas-interfaces}

The tests cover specific cases listed in the [production report](./produccion). Version names are planning targets. Measure your own program with `vela bench` and `vela profile` using the [measurement procedure](./development#metrics).

## Proposed milestones and acceptance criteria {#plan-de-trabajo-y-criterio-de-cierre}

| Target | Available implementation | Remaining acceptance criteria |
| --- | --- | --- |
| 0.6 · Projects | ✅ [Dependency watching, invalidation and a 513-function benchmark](./release-06#build) | ✅ [Type namespaces](./modulos#type-namespaces) and a [persistent cache per declaration](./development#body-cache) are ready for the next version. |
| 0.7 · Web | ✅ [Controllers, sync and async filters, async routes, JWT, roles, CORS, throttling, TLS and WebSockets](./development#web) | ✅ [Policies for each resource, key rotation, and load and cancellation tests](../guides/protect-api) are ready for the next version. |
| 0.8 · Data | ✅ [Live schema checks and migration recovery after PostgreSQL promotion](./next#recovery) | 🟡 Cluster orchestration and durable replication remain operator responsibilities. |
| 0.9 · Architecture | ✅ [Shared expression opcodes, type conversions, call targets and control regions](./next#ir) | 🟡 Decouple the remaining type binding from C# emission. |
| 1.0 · Stability | ✅ [Language contracts and compatible upgrades on Windows x64 and Linux x64](./next#ffi), the [complete grammar](../language/grammar) and the [memory model](../language/specification#memory) | 🟡 Check native upgrades on other targets. |
| 1.1 · Interoperability | ✅ [Reusable callbacks with context and nested record returns in the portable ABI](./next#ffi), with [records in callbacks and calls from several threads](../examples/native-targets#callback-records) after 0.7.0 | ℹ️ Portable records contain numbers, `Bool` and other records. Text and lists use `public ffi fn`. |
| 1.2 · Language | ✅ [Typed YAML for generic records, maps, lists, arrays and options](./next#yaml), with [several documents, aliases and standard tags](../examples/data-formats#yaml-documents) after 0.7.0 | ℹ️ Tags of other types and complex keys are rejected. |
| 1.3 · Targets | ✅ [Compressed browser sites, native adapters and target-specific NuGet locks](./next#targets) and [applications in Chromium, Firefox and WebKit, and on the Windows and Linux desktop](../guides/apps#limits) | 🟡 Check macOS, ARM64 phones, iPhones and each third-party package. |
| 2.0 · Systems | ✅ [LLVM application bitcode, portable record transfers, stream and aggregate loans](./next#loans) | 🟡 Standalone LLVM remains a subset. Loan checking is opt-in. |

## Follow development {#donde-seguir-los-cambios}
See the [changelog](/release/changelog), [CI results](https://github.com/stescobedo92/VelaMiniCompiler/actions/workflows/ci.yml) and [release examples](/examples/). The site imports runnable project files at build time. Changes to those samples trigger a GitHub Pages rebuild.
