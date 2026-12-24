---
title: Vela examples
description: Find complete programs by task and run them with Vela 0.10.0. Compare output, expected diagnostics and platform requirements.
---

<script setup>
import ExampleFinder from '../.vitepress/theme/ExampleFinder.vue'
</script>

# Vela examples

Choose what you want to build. Each guide includes code, commands and a way to check the result. Search by task, language feature or platform. [Get the examples](#setup) or [start with a single file](#lessons).

<ExampleFinder />

## Get the 0.10.0 examples {#setup}

Install the [full Vela distribution](../getting-started/install) and the SDK specified by [global.json](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.10.0/global.json). Use a fresh directory for experiments. The installer supplies the tools. The following checkout supplies the code, manifests, migrations, test clients and local dependencies used in these guides.

~~~sh
git clone --branch v0.10.0 https://github.com/stescobedo92/VelaMiniCompiler.git Vela-0.10.0
cd Vela-0.10.0
vela --version
vela doctor
vela run examples/hello.vela
~~~

You should see `vela 0.10.0`, the runtime and its adapters, then `Hello, Vela!`. You can also [download the source ZIP](https://github.com/stescobedo92/VelaMiniCompiler/archive/refs/tags/v0.10.0.zip) and open the extracted folder. Historical compatibility tests need Git history. If your CLI is older, [build a local copy](../overview/modulos#preparar-la-cli) and substitute `dotnet $vela` for `vela`.

Start each recipe at the root of this checkout unless its first step changes directory. `vela check` checks the source, `vela test` runs test functions and `vela run` executes `main`. Native and device targets need [additional tools](../overview/platforms).

## Step-by-step lessons {#lessons}

### Beginner {#beginner}

| Example | What it teaches |
| --- | --- |
| [Hello and control flow](/examples/hello-control-flow) | Variables, loops, `switch`, recursion |
| [Records, enums and match](/examples/records-enums-match) | Records, enums with data, `Option`/`Result`, exhaustive `match` |
| [Advanced collections](/examples/advanced-collections) | `OrderedMap`, `MultiMap`, `LruCache`, `Trie`, and `UnionFind` with deterministic ordering |
| [JSON file report](/examples/json-file-report) | File I/O, JSON access, classes with primary constructors |

### Intermediate {#intermediate}

| Example | What it teaches |
| --- | --- |
| [SQLite notes (parameterized)](/examples/sqlite-notes) | SQLite with bound `$1…$n` parameters; an injection payload stored as data |
| [Handle failures](/guides/failures) | A duplicate key, a missing file, a server that does not answer and a failed `assert` |
| [REST API with an authorized route](/examples/rest-api) | Kestrel routes, header-aware handlers, the loopback client |
| [Swagger-enabled API](/examples/swagger-api) | Offline Swagger UI, OpenAPI descriptions, examples, and Bearer metadata |
| [Concurrent pipeline](/examples/concurrent-pipeline) | Channels, task groups, mutexes, cancellation |

### Advanced {#advanced}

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
