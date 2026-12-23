# Vela

Vela is an experimental, statically checked language and compiler written in C#.
It produces a native executable for the current operating system by default and
uses a compact, source-aware runtime. Its syntax deliberately follows the
familiar C#/Java model: braces delimit blocks and semicolons terminate simple
statements.

## Vela 0.7.0

[Install the distribution](https://github.com/stescobedo92/VelaMiniCompiler/releases/tag/v0.7.0) and run `vela --version` and `vela doctor`. The [English guide](https://stescobedo92.github.io/VelaMiniCompiler/overview/next.html) and [guía en español](https://stescobedo92.github.io/VelaMiniCompiler/es/overview/next.html) cover typed YAML, database schemas, native interoperability, resource ownership and Native AOT. Use `vela new app Stock` to try the [desktop, WebAssembly and Android examples](https://stescobedo92.github.io/VelaMiniCompiler/overview/platforms.html). The same guide covers experimental Multiboot and AVR firmware targets and their hardware limits.

## Why Vela

- **Native by default.** `vela build` publishes a Native AOT `.exe` on Windows,
  an executable on Linux/macOS, or a native shared library (`.dll`, `.so`, or
  `.dylib`) for a library package.
- **Small deployable output.** The verified Windows `vela-app` sample, including
  `main.exe`, `vela_math.dll`, and the ABI manifest, is about **1.77 MiB**. Debug
  symbols and XML documentation are not deployed with a native artifact.
- **Predictable safety.** Integer and decimal arithmetic is checked; divide by
  zero, floating non-finite results, null dereferences, invalid casts, and array
  bounds failures become Vela runtime errors with source locations.
- **Fast core collections.** `Vector`, `HashMap`, `HashSet`, `Queue`, `Stack`,
  `RingBuffer`, `BitSet`, `SortedMap`, `SortedSet`, `Deque`, `PriorityQueue`,
  `LinkedList`, `OrderedMap`, `MultiMap`, `LruCache`, `Trie`, and `UnionFind`
  use Native-AOT-safe .NET data structures with documented ordering and
  complexity contracts.
- **A familiar object model.** Classes use mandatory primary constructors and
  may implement any number of compiler-validated interfaces. Structs, records,
  generics, arrays, nullable values, boxing, and checked unboxing are available.
- **Explicit domain flow.** `Option<T>` and `Result<T,E>` have typed factories,
  while exhaustive `match` catches missing enum or result cases at compile time.
- **Local, reproducible packages.** A `vela.toml` graph resolves deterministic
  local dependencies and records their manifest hashes in `vela.lock`.
  `source-library` packages are linked as Vela source (so they retain classes,
  enums, generics, and `Option<T>`), while `library` packages export a native ABI
  manifest for scalar cross-process calls.
- **Clear builds and diagnostics.** The CLI uses color-aware terminal output,
  shows every compiler phase by default, supports `--quiet`, and exposes raw
  Native AOT publishing output with `-vv`.

## Current feature set

- Types: `Void` returns, `Int`, `UInt`, `Long`, `Float`, `Double`, `Decimal`, `Bool`, `Text`
  (`String` alias), `Any`, `Array<T>`, `Option<T>`, `Result<T, E>`, and generic
  collection and tuple types, plus `Future<T>` and `Cancellation` for asynchronous work.
  There is intentionally no `UFloat` type.
- Checked conversions such as `Int(value)`, `UInt(value)`, `Long(value)`,
  `Float(value)`, `Double(value)`, and `Decimal(value)`.
- Named/default arguments with exactly-once evaluation, tuple/record
  destructuring, and compile-time `@since`, `@deprecated`, `@experimental`, and
  `@doc(hidden)` metadata.
- Brace-based `if`/`else`, `for`, `while`, `break`, `continue`, exhaustive
  `match`, and literal
  `switch` cases with no fall-through. Strongly typed `enum` values require an
  exhaustive `switch` unless a `default` branch is present. Bitwise `&`, `|`,
  `^`, `~`, `<<`, `>>` (and their compound assignments) work on integer types
  with validated shift counts, maps iterate as `(key, value)` entries
  (`for (k, v) in map`), `PriorityQueue` iterates in pop order, and `BitSet`
  iterates its set bit indexes.
- Comments for editor tooling: `//`, nested `/* ... */`, `///`, and `/** ... */`.
  Documentation is preserved with exact spans and validates `@param` and
  `@returns` where applicable.
- Deterministic `defer` with lexical scope, last-in-first-out execution, and
  argument snapshots. `try`/`catch`/`finally` handles source-aware Vela runtime
  exceptions and exposes `error.message` plus `error.source_location`.
- `async fn`, `await`, `Future<T>`, and explicit `Cancellation`. Async TCP keeps
  sync programs unchanged and emits .NET async state machines only when used.
  Structured concurrency adds typed `Channel<T>` plus `vela.concurrent`
  mutexes, reader/writer locks, `sleep_async`, and task groups that cancel
  siblings on the first failure.
- `include vela.core;` for the core surface and `include package.name as alias;`
  for manifest-declared native or source-linked package dependencies.
- Explicit core modules: `json`, `crypto`, `tcp`, `text`, `math`, `time`,
  `random`, expanded `io`, `encoding`, `env`, `system`, `console`,
  cross-platform Avalonia `gui`, REST/GraphQL (`http` / `graphql`) with
  embedded Swagger/OpenAPI, gRPC (`grpc`), Microsoft DI-style dependency
  injection (`di`), SQLite/PostgreSQL (`sqlite` / `postgres`), and
  `vela.concurrent`.
- Typed callbacks (`Fn<...>`) with capturing lambdas (up to 16 parameters of
  any type) and function-value calls.
- Source-linked `vela.std.cli` and `vela.std.log` packages for typed command
  definitions, O(1) expected option lookup, level filtering, terminal-aware
  color, stderr routing, and structured JSON that reuses `vela.core.json`.
- `public ffi fn` exports scalar native ABI functions. Cross-package imports
  support `Bool`, `Int`, `UInt`, `Long`, `Float`, `Double`, `Decimal`, `Text`,
  and `Void`, including C11 header generation via `VelaAbiHeaderWriter`. ABI v3
  also carries `Array<T>` and `Option<T>` of one scalar type as bounds-checked
  buffer payloads.
- Package restore client (`vela package restore`) for `file://` and HTTP
  registries (`.vlpkg`), plus a minimal self-hosted registry server.
  `vela package search/add/remove/update/outdated` discovers those packages
  and manages registry dependencies in `vela.toml`.
- Project scaffolding and watch mode: `vela new console|api|library|gui|package`
  creates a ready-to-check project, and `vela watch [--test]` reruns checks or
  tests when `.vela` files or `vela.toml` change.
- Language server (`vela-lsp`) with `--stdio` and `--check-file`: diagnostics,
  hover, go to definition, references, completion, rename, and document symbols.
  It also serves signature help, quick fixes, inlay hints, semantic tokens, and
  document formatting.
- Debug adapter (`vela-dap`) with `--stdio`: statement-level breakpoints and
  stepping for programs launched through `vela run`, with bounded variable
  inspection and read-only path evaluation (`user.scores[1]`) while stopped,
  plus `vela doc` for Markdown API pages and `vela test --coverage` for
  statement coverage with uncovered-line reporting.

## Repository layout

```text
src/
  Vela.Core/       Source text, diagnostics, lexer, parser, AST, and semantics
  Vela.Runtime/    Checked numeric operations, safe values, collections, ABI types
  Vela.Ui.Runtime/ Avalonia GUI helpers for vela.core.gui
  Vela.Http.Runtime/ Kestrel REST + GraphQL helpers
  Vela.Grpc.Runtime/ gRPC server, client and Protobuf
  Vela.Backend/    C# emission, packages, ABI manifests, and Native AOT publishing
  Vela.Cli/        Color-aware command-line compiler
tests/
  Vela.Core.Tests/ Parser and diagnostic tests
  Vela.Backend.Tests/ Emission, package, and publishing tests
  Vela.Runtime.Tests/ Runtime-value and collection tests
examples/          Runnable Vela source and package examples
docs/              Language and engineering documentation
```

## Prerequisites

- .NET SDK 10.0 or later.
- A host supported by the installed .NET Native AOT toolchain for native builds.

## Build and test

```powershell
dotnet build Vela.slnx
dotnet test Vela.slnx
```

## Install a release

GitHub releases publish Native AOT compiler artifacts for Windows x64, macOS
(Apple Silicon and Intel), and Linux x64. Artifacts receive platform signatures
when release credentials are configured; unsigned releases carry an explicit
warning and still include checksums and GitHub provenance attestations. Windows
offers both an MSI and a normal graphical setup wizard; macOS offers PKG and
DMG; Linux offers DEB and RPM packages. Each installer makes `vela` available
globally after installation. Portable ZIP/TAR archives include the adjacent
runtime support project required by `vela run` and `vela build`; use those
instead of copying the bare executable alone.

For release signing, verification, CI behavior, and exact install commands, see
[the release and installation guide](docs/releasing.md).

## Install locally (developer machine)

Publish Native AOT `vela` into your user profile and add it to PATH:

```powershell
pwsh -File .\eng\install-local.ps1
```

Then open a new terminal and use the global command:

```powershell
vela run .\examples\factorial.vela
vela run .\examples\ui-components.vela
```

On macOS/Linux: `./eng/install-local.sh` (symlink under `~/.local/bin`).
Official MSI/PKG/DEB/RPM installers also put `vela` on PATH; see
[releasing.md](docs/releasing.md).

## Use the compiler

With an installed `vela` on PATH:

```powershell
vela run .\examples\factorial.vela
vela check .\examples\types-objects.vela
```

From the repository without installing:

```powershell
dotnet run --project .\src\Vela.Cli -- run .\examples\factorial.vela
```

Check a source file without producing output:

```powershell
dotnet run --project .\src\Vela.Cli -- check .\examples\types-objects.vela
```

`examples/diagnostics.vela` is deliberately invalid and produces a source-mapped
diagnostic.

Publish a host-native application. `--target auto` is the default:

```powershell
dotnet run --project .\src\Vela.Cli -- build .\examples\factorial.vela `
  --output .\artifacts\factorial
```

On Windows the artifact is `artifacts\factorial\factorial.exe`; on Linux and
macOS it is an executable without an extension. Use `vela targets` to display
the selected target, `--color never` for plain logs, `--quiet` to suppress normal
build progress, or `-vv` to show the raw .NET publishing command output.
In an interactive terminal, Vela uses TrueColor by default; use `NO_COLOR=1`
or `--color never` to disable it.

Build a native library and an application that imports it:

```powershell
dotnet run --project .\src\Vela.Cli -- build .\examples\packages\vela-math --lib `
  --output .\artifacts\vela-math

dotnet run --project .\src\Vela.Cli -- build .\examples\packages\vela-app `
  --output .\artifacts\vela-app

.\artifacts\vela-app\main.exe
```

The final command prints `42` on Windows. The equivalent executable name is
selected automatically on Linux and macOS.

Run a source-linked standard-library package application. No DLL/SO is produced
for these dependencies: Vela links only the required source and Native AOT trims
the result.

```powershell
dotnet run --project .\src\Vela.Cli -- run .\examples\packages\vela-std-app
```

The example uses `vela.std.cli`, `vela.std.config`, `vela.std.log`, and
`vela.std.test`. `vela.std.config` and `vela.std.log` route all JSON work through
the one `vela.core.json` implementation; they do not contain another parser.

## Publish a package to the Vela gallery

`vela package` covers the NuGet-style publish workflow used by the Vela
packages site: pack a `.vpkg` archive from a `vela.toml` package, authenticate
once per registry source, and push.

```powershell
# 1. Pack your module (SemVer 2.0; --version overrides the manifest version)
vela package pack .\src\MyLib --version 1.0.0

# 2. Authenticate with an API key from your publisher profile
vela package login --source https://packages.vela.dev/v3/index.json

# 3. Push the .vpkg artifact to the gallery
vela package push .\src\MyLib\artifacts\MyLib.1.0.0.vpkg
```

The API key can also come from `--api-key` or the `VELA_API_KEY` environment
variable; interactive logins prompt with hidden input. Credentials are stored
per source in `~/.vela/credentials.json` (DPAPI-encrypted for the current user
on Windows; owner read/write only on Linux/macOS). Pushes require HTTPS
except for loopback development registries. A source ending in `.json` is
treated as a NuGet-style service index and its `PackagePublish` resource is
used as the upload endpoint; any other URL is used directly.
`vela package logout` removes a stored credential.

The self-hosted registry server only accepts publishes when a publish key is
configured (`Registry__ApiKey`), and published versions are immutable: set
the same key with `vela package login` before pushing, and bump the version
to publish a fix instead of overwriting an existing one.

For source-library (`.vlpkg`) registries, discovery and dependency management
are separate from the `.vpkg` gallery flow above:

```powershell
vela package search math --source https://registry.example/
vela package add acme.math@^1.0.0 . --source https://registry.example/
vela package outdated .
vela package update .
vela package remove acme.math .
```

`add` restores the package into the local cache, writes a
`name = { version = "...", source = "..." }` dependency, and rewrites
`vela.lock`; builds then resolve that dependency from the verified cache. Run
`vela package update <name> --version ^2.0.0` to move one dependency to a new
range.

Pass arguments to a Vela program after `--`:

```powershell
dotnet run --project .\src\Vela.Cli -- run .\examples\packages\vela-cli-app -- --name Ada --json
```

Check the async plaintext HTTP example without contacting a remote endpoint:

```powershell
dotnet run --project .\src\Vela.Cli -- check .\examples\packages\vela-http-app
```

`vela.std.http` is an opt-in, bounded HTTP/1.1-over-TCP helper for trusted
plaintext endpoints, with caller-supplied headers and POST bodies, so minimal
applications keep their small runtime footprint. For TLS, redirect limits,
response headers/status, and streamed bodies use `vela.core.http`
(`http.request_send`, `http.request_stream`), which is backed by the .NET
HTTP stack over one pooled handler.

Try the progressive examples:

```powershell
dotnet run --project .\src\Vela.Cli -- run .\examples\control-flow.vela
dotnet run --project .\src\Vela.Cli -- run .\examples\collections-extended.vela
dotnet run --project .\src\Vela.Cli -- run .\examples\collections-advanced.vela
dotnet run --project .\src\Vela.Cli -- run .\examples\dependency-injection.vela
dotnet run --project .\src\Vela.Cli -- run .\examples\api-swagger.vela
dotnet run --project .\src\Vela.Cli -- run .\examples\core-text-math.vela
dotnet run --project .\src\Vela.Cli -- run .\examples\secure-message.vela
dotnet run --project .\src\Vela.Cli -- run .\examples\file-json-report.vela
dotnet run --project .\src\Vela.Cli -- run .\examples\language-foundations.vela
dotnet run --project .\src\Vela.Cli -- run .\examples\match-option-result.vela
dotnet run --project .\src\Vela.Cli -- run .\examples\system-exec.vela
dotnet run --project .\src\Vela.Cli -- run .\examples\io-workspace.vela
dotnet run --project .\src\Vela.Cli -- check .\examples\tcp-echo-client.vela
dotnet run --project .\src\Vela.Cli -- run .\examples\packages\vela-std-app
dotnet run --project .\src\Vela.Cli -- run .\examples\packages\vela-cli-app
dotnet run --project .\src\Vela.Cli -- run .\examples\packages\vela-logging-app
dotnet run --project .\src\Vela.Cli -- run .\examples\packages\vela-server-tool
```

`tcp-echo-client.vela` is intentionally only checked by default; execute it
only against a trusted local echo server.

## Vela at a glance

```vela
include vela.core;

class Counter(start: Int) implements Printable {
    var value: Int = start;

    fn increment() -> Int {
        self.value = self.value + 1;
        return self.value;
    }

    fn text() -> Text {
        return "Counter";
    }
}

interface Printable {
    fn text() -> Text;
}

fn main() -> Void {
    let counter = Counter(41);
    let next: Int = counter.increment();
    print(next);
}
```

The VitePress documentation site is published at
https://stescobedo92.github.io/VelaMiniCompiler/ — guides cover install, the
language, GUI, REST/Swagger, dependency injection, GraphQL, gRPC, packages,
testing, debugging, and graded examples. Preview it locally:

```powershell
cd docs
npm ci
npm run docs:dev
```

Legacy DocFX materials are under `docs/_archive/`; design plans live in
`design/superpowers/`.

## Status

Vela is an educational compiler project with a deliberately small, testable
surface. Remote registries, cross-library object/collection ABI handles, and
imported `Text`/`Decimal` call marshalling are planned rather than represented as
completed features.
