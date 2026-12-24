---
title: "Overview"
description: "What Vela can build, what ships in the current release, and how to verify the compiler with runnable projects."
---

# Overview

Find a [complete example by task](../examples/) or read [what is new in Vela 0.11.0](../release/changelog#v0-11-0) and [application and firmware examples](./platforms).

Vela compiles `.vela` files to C# and uses the .NET SDK to produce executables and libraries. The same language can drive a command-line tool, a desktop application or an HTTP service. Each application needs a different set of components at deployment.

Run the [integration examples](./development) for controllers, nested JSON, typed SQL, NuGet, Native AOT with SQLite and the LLVM and WebAssembly subset.

With the local compiler, follow [a record from Vela to C and C++](./next#ffi), try [ownership checks on inventory](./next#loans) and compare [the same package on Native AOT and WebAssembly](./next#adapters). Each example lists prerequisites and a way to verify the result.

::: tip Choose the right compiler
Install [Vela 0.11.0](https://github.com/stescobedo92/VelaMiniCompiler/releases/tag/v0.11.0) and use the [matching examples](https://github.com/stescobedo92/VelaMiniCompiler/tree/v0.11.0/examples). See the walkthroughs of [0.7.0](./next) and [0.6.0](./release-06) and [compatibility checks](./support) for earlier releases. Review the [current limits](./evolucion).
:::

## What we verified {#estado-de-la-verificacion}
On Windows x64, the inventory CLI ran as a Native AOT executable and the HTTP API with SQLite ran both as a framework-dependent application and as a [native executable](./development#aot). Tests executed **100% of the statements in the routes and repository** of the API. The [coverage report and its limits](./produccion#como-interpretar-el-100) explain how to interpret that result.

## What you can build {#que-puedes-construir}
| Application | Examples in 0.11.0 | Check before deployment |
| --- | --- | --- |
| CLI tools, batch jobs and utilities | [Files, JSON, collections and processes](/reference/core-modules), arguments and tests | File permissions, input limits and native publishing on each platform |
| Internal services and REST APIs | [HTTP](/guides/rest), [Swagger](/guides/swagger), [dependency injection](/guides/dependency-injection), GraphQL and gRPC | .NET runtime, authentication, transport security, limits, logs and load |
| Data applications | [SQLite, PostgreSQL and DuckDB](/guides/data), SQL parameters and migrations | Locking, pooling, transactions, recovery and schema compatibility |
| Desktop applications | [Windows, forms, events and controls](/guides/gui) | Graphics support, accessibility and distribution on each platform |
| Native integrations | [Shared libraries and C ABI](/guides/native-interop) | Supported types, resource ownership and tests with the actual consumer |
| Data formats and binary I/O | [Typed YAML, nested JSON, XML, streams and SIMD](../examples/data-formats) | Limits on structure, depth, size and invalid encodings |
| Browser applications | [Offline application](../guides/apps#offline), [Stockroom](./platforms#web), [portable and managed Wasm](../examples/native-targets#portable) | Different entry points, browser dependencies and download sizes |
| Android applications | [Stockroom APK](./platforms#android) | Tested on an API 35 x86-64 emulator. ARM64 was cross-compiled only. Use your own signing key for distribution. |
| Experimental systems | [Multiboot terminal](./platforms#kernel) and [periodic filters](./platforms#time) | QEMU and simavr. Hardware deadlines, general operating systems and host drivers are outside this scope. |

For a first project, choose a CLI with bounded input or an internal service. Before exposing an endpoint, use the [production checklist](./produccion). Vela 0.11.0 includes [desktop, WebAssembly and Android apps, an x86 kernel and ATmega2560 firmware](./platforms). Simulator tests cover the listed configurations. Physical timing remains unverified.

## Compiler scope {#alcance-del-compilador}
- The [language](/language/tour) provides types, functions, generics, records, interfaces, patterns, `Option` and `Result`. Some arithmetic and index checks run at execution time.
- The [CLI](/reference/cli) supports formatting, analysis, tests, statement coverage and documentation. Editor tools include a language server and a [debugger](/guides/debugging). Editor navigation may cover fewer cases than the package compiler.
- [Manifests, local dependencies, the registry and lockfiles](/guides/packages) describe a build. Keep the manifest and lockfile with the code you deploy.
- The compiler emits C# and uses .NET libraries. The memory model stays managed with Native AOT. The [target and publishing mode](/guides/targets) determine whether users need to install a runtime.

## How to read support status {#que-significa-el-estado-de-soporte}
| Status | Evidence |
| --- | --- |
| Released | Included in the indicated release. Adapters and system prerequisites may apply. |
| Verified | A reproducible check passed in the stated configuration. Results apply to that scenario. |
| In development | Implemented in source and awaiting a release. |
| Experimental | Available with significant restrictions, such as [WebAssembly](/guides/targets#webassembly-experimental). |
| Planned | A design goal. Avoid depending on it for deployment. |

A successful build checks part of the program's contract. Production readiness also depends on the deployed artifact, failure handling and operational conditions.

## Practical paths {#recorridos-practicos}
1. [Install Vela](/getting-started/install) and [run a program](/getting-started/first-program) with the published release.
2. Use the [inventory project](./modulos) to separate business rules from tests.
3. Follow the [Tasks API](./tareas) from dependency registration through HTTP requests and persistence.
4. Repeat the [end-to-end checks](./support) and review the [production checklist](./produccion) and [known limits](./evolucion).
