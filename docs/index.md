---
layout: home

hero:
  name: Vela
  text: Native-first language and compiler.
  tagline: Build desktop GUI tools and networked APIs with checked semantics, Native AOT output, packages, an LSP and a real debugger — from one small toolchain.
  actions:
    - theme: brand
      text: Quick start
      link: /getting-started/first-program
    - theme: alt
      text: Overview
      link: /overview/
    - theme: alt
      text: View on GitHub
      link: https://github.com/stescobedo92/VelaMiniCompiler
    - theme: alt
      text: Install
      link: /getting-started/install

features:
  - icon: 🛡️
    title: Checked by construction
    details: Checked arithmetic, indexes, casts and null access with source-aware runtime errors. Parameterized SQL and credential-safe HTTP are built into the adapters, not bolted on.
  - icon: ⚙️
    title: Native AOT output
    details: C# emission over a compact trimmable runtime, with framework-dependent, single-file and Native AOT publish modes plus RID target aliases.
  - icon: 🧩
    title: Opt-in core modules
    details: GUI, HTTP with Swagger/OpenAPI, dependency injection, GraphQL, gRPC, SQLite, PostgreSQL, JSON, processes and more load only when you include them, keeping small programs small.
  - icon: 📦
    title: Packages with signed registries
    details: Local path packages, .vlpkg source registries with TUF verification, search/add/update from the CLI, and a deterministic vela.lock.
  - icon: 🐞
    title: Language server and debugger
    details: vela-lsp for navigation, completion, rename and hints; vela-dap for breakpoints, stepping, variable inspection and read-only evaluation.
  - icon: 🚀
    title: Batteries-included CLI
    details: vela new scaffolds console, API, library, GUI and package projects; check, test with coverage, fmt, watch, doc and build complete the loop.
---

## Why Vela?

Vela keeps one small, explicit surface from source to shipped binary: a brace-based
language, exhaustive `match`, typed collections and structured concurrency,
compiled through C# to a trimmable runtime. Adapters (GUI, HTTP, gRPC, databases)
activate only when imported, so a hello-world Native AOT binary stays small
while a full API or desktop app is still one `vela build` away.

```vela
include vela.core.http as http;
include vela.core.console as console;

fn main() -> Int {
    let server = http.create_server("127.0.0.1", 8080);
    http.get(server, "/health", fn() -> Text {
        return "{\"ok\":true}";
    });
    console.write_line("Listening on http://127.0.0.1:8080");
    return http.run(server);
}
```

## Start in one minute

```powershell
vela new console hello
cd hello
vela test .
vela run .
```

## What's in the box

- **Language** — records, classes with primary constructors, enums with data,
  constrained generics, lambdas, async/await, contracts and `@test` functions
- **CLI** — `check`, `run`, `test --coverage`, `fmt`, `doc`, `watch`, `new`,
  `build`, `targets`, `clean`
- **Packages** — local, source-library and gallery flows with `vela.lock`
- **Tooling** — `vela-lsp`, `vela-dap`, formatter, API documentation generator
- **Interop** — `public ffi fn` native exports (ABI v3) and typed imports

## Learn by example

The [examples section](/examples/) goes from hello-world and control flow to
advanced collections, a parameterized SQLite store, authenticated and
Swagger-enabled REST routes, dependency injection, a concurrent pipeline,
publishing a package, composed GUI workspaces, calling Vela from C, and a full
debug session.

::: info
Vela is experimental. These pages describe what ships in the repository today,
including the unreleased 0.5 toolchain work; the VS Code extension is planned
as a later phase on top of the existing LSP and DAP servers.
:::
