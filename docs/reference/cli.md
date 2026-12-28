---
title: CLI reference
description: vela check, run, test, fmt, build, package, related flags, and editor support.
---

# CLI reference

See [application and firmware targets](/overview/platforms) for desktop, browser, Android, Multiboot and ATmega2560 examples using the local CLI.

~~~text
vela new console|api|library|gui|package|app|kernel|realtime <name>
vela build <file-or-package> --target desktop|web|android|kernel-x86|realtime-x86|realtime-avr
~~~

See [what is new in 0.14.0](/release/changelog#v0-14-0). Use the examples from tag `v0.14.0`.

For practical measurements, see the [development examples and their limits](/overview/development#metrics).

Read [loans and targets](/overview/next#loans) and [compatibility](/language/specification#wire) before distributing a library.

~~~text
vela ir file.vela --target hir|mir
vela ir file.vela --target bitcode|llvm --output directory
vela portable file.vela --target shared --output directory
vela abi-check baseline.velaabi.json candidate.velaabi.json
vela nuget-lock package --target rid --mode native-aot
~~~

`ir --target llvm` produces the application module through WebAssembly AOT and requires Clang. `portable --target llvm` emits standalone LLVM for the portable subset. The AOT dependency lock is stored as `vela.nuget.<rid>.aot.lock.json` separately from the managed lock.

The [0.6.0 guide](/overview/release-06) covers the following commands and prerequisites.

~~~text
vela --version
vela nuget-lock [package] [--target rid]
vela bench [file.vela | package] [--check]
vela profile [file.vela | package] [-- arguments...]
vela portable file.vela --target llvm|object|native|wasm32|wasi [--output directory]
~~~

::: info Vela 0.14.0
Use `vela doctor` to verify the runtime and the [C++ linker](/getting-started/install#native-linker) of native builds. Run `vela workspace check examples/packages` and `vela workspace test examples/packages` from the [example checkout](../examples/#setup). See the [tested command sequence](../examples/project-tools#checks).
:::

```text
vela check <file|package>
vela run <file|package> [-- program args]
vela test <file|package|directory> [--filter text] [--coverage]
vela fmt [file|directory] [--check] [--write]
vela vet <file|package> [--deny-warnings]
vela repl
vela doc [file|directory] [--output directory | file.md]
vela build <file|package> [--output dir] [--target rid] [--mode native-aot|single-file|framework-dependent]
           [--optimize speed|size] [--cpu x86-64-v2|x86-64-v3|x86-64-v4|native]
vela targets
vela clean
vela new <console|api|library|gui|package> <name> [--output dir]
vela watch [file|package] [--test]
vela package pack [package-directory] [--version semver] [--output dir]
vela package login [--source url]
vela package push <archive.vpkg> [--source url]
vela package logout [--source url]
vela package restore [package-directory] [--locked] [--offline]
vela package restore <name> [--version range] [--source url] [--trusted-root root.json | --allow-unsigned]
vela package search [query] [--source url]
vela package add <name>[@range] [package-directory] [--source url]
vela package remove <name> [package-directory]
vela package update [package-directory] | <name> --version range [--source url]
vela package outdated [package-directory] [--source url]
```

Common flags: `--color auto|always|never`, verbosity / `--quiet`.

`run` and `build` are incremental. Each program/output pair keeps a workspace in
the system temp directory's `vela` folder. Since version 0.8.0, Linux and macOS use
`~/.vela/build`, which only the current user can open. The administrator account
uses `/var/cache/vela/build` on Linux. With `VELA_BUILD_DIR`,
Vela uses the `vela-build` folder inside the directory you choose. Vela creates
that directory if needed and rejects one that every account can write to. Choose one whose owner and group you
trust, because Vela runs the programs stored there. Unchanged files are not rewritten, and
when the generated code, project, `global.json`, linked runtime sources, and
published outputs are all unchanged the .NET SDK is not invoked at all.
`vela clean` deletes that cache. Since version 0.8.0, large packages also keep the
[generated code of unchanged functions](../overview/development#body-cache) there. `run` streams output live, forwards standard
input, and runs the program in the current directory. Ctrl+C cancels any
command, kills the SDK or program process tree, and exits with code 130.

A program that ends with a [failure that nobody caught](../guides/failures#uncaught) writes one
line to standard error, and `run` returns 1. Set `VELA_BACKTRACE` to `1` to add the
stack trace of .NET.

Vela supports Native AOT for SQLite. HTTP applications
use the framework by default. To [publish an HTTP application natively](/overview/development#aot)
pass `--mode native-aot`. Explicit Native AOT builds natively or reports failure. See the [tested adapters](/overview/next#adapters). `--target` accepts .NET runtime identifiers plus the
aliases `windows`, `linux`, `macos`, `wasm`, `wasm32`, and `wasi`; `vela targets`
lists the known targets and whether Native AOT can publish each from the current
host. Native AOT does not cross operating systems, so cross-OS requests fail
early and should use a matching host or a portable publish mode. See [the browser and WASI prerequisites](/overview/next#targets). Single-file `--target wasm32` and `--target wasi` use [Clang by default](/overview/release-06#wasm) without a publish mode.

`--check` and `--write` are accepted only by `fmt`, `--filter` and
`--coverage` only by `test`, `--deny-warnings` only by `vet`, and
`--trusted-root`/`--allow-unsigned` only by `package restore` (and never
together), `--locked` only by `package restore` of a project and by the
commands that compile one, and `--offline` only by `package restore` of a project; any other use is rejected while parsing the command line.

## Lock files {#locks}

A project has a `vela.lock` for its Vela packages, and one more file for each target
when it has a `[nuget]` section. Commit all of them. Vela creates the missing ones:

| Command | NuGet lock |
| --- | --- |
| `vela run`, `vela test` | `vela.nuget.lock.json` |
| `vela build --target win-x64` | `vela.nuget.win-x64.lock.json` |
| `vela build --target win-x64 --mode native-aot` | `vela.nuget.win-x64.aot.lock.json` |

An existing NuGet lock is never changed by these commands. After a change in
`[nuget]`, or a new .NET SDK for the native lock, run `vela nuget-lock` with the same
`--target` and `--mode`.

In CI, add `--locked` to `check`, `vet`, `run`, `test`, `build` or `workspace`. The
command then fails instead of creating or changing a lock file:

```sh
vela test . --locked
vela build . --locked
```

## Scaffolding and watch

`vela new <template> <name>` creates a dependency-free starter project
(`console`, `api`, `library`, `gui`, `package`, `app`, `kernel`, or `realtime`) with `vela.toml`, a source
file under `src/`, a README, and a `.gitignore`; `--output` chooses the parent
directory and non-empty targets are rejected.

`vela watch [file|package]` runs `check` once, then re-runs it after `.vela`
or `vela.toml` changes (debounced, ignoring `bin/`, `obj/`, `.vela/`,
artifacts, and lockfile rewrites). `vela watch --test` re-runs the test suite
instead. Ctrl+C stops the watcher with exit code 130.

## Tests

`vela test` builds the program in test mode and runs its `@test` functions
(top-level, no parameters or generic parameters, returning `Void`; `async fn` is
allowed) one after another in declaration order. `main` and top-level script
statements do not run. A test fails when an `assert` fails or a runtime error
escapes it:

```text
running 2 tests
test suma_funciona ... ok (0.23 ms)
test suma_negativos ... FAILED (0.06 ms)

failures:
  suma_negativos (suma.vela:15:4)
    assertion failed: suma(-2, -3) == -4 (suma.vela:16:5)

test result: FAILED. 1 passed; 1 failed; 0 filtered out; finished in 0.97 ms
```

- Locations print the source path the CLI resolved (shortened above).
- `--filter text` runs only the tests whose name contains `text`, ignoring case;
  the rest count as filtered out.
- The exit code is 0 when every selected test passes and 1 otherwise.
- Only the application's own tests run, not those of its source-library
  dependencies.
- `--coverage` builds an instrumented test program in its own workspace, prints
  per-file statement coverage and uncovered lines, and writes `coverage.json`
  under `coverage/` (or `--output`). It preserves the test run's exit code.
- The test build keeps its own cached workspace, separate from `vela run`, so
  alternating the two commands rebuilds neither.
- `VEL3038` rejects a test that takes parameters or generic parameters, does
  not return `Void`, or is named `main`; `@test` with arguments, or on anything
  other than a top-level function, is `VEL3026`. `VELW007` warns when there are
  no tests.

When the target is a directory **without** a `vela.toml`, `vela test` instead
discovers standalone `*_test.vela` programs below it: each file compiles as an
ordinary program and passes by exiting with code 0, so plain `assert`s are
enough for checks outside a package. Compilation failures count separately in
the summary, and the command exits 1 unless every discovered file passes.

## Formatting

`vela fmt` formats one file, or every `.vela` file under a directory (the
current directory by default), skipping `bin`, `obj`, `artifacts`,
`node_modules`, and hidden directories. It indents with four spaces per bracket
nesting level and normalizes spacing within each line, but keeps the author's
line breaks and comments. A line longer than 100 characters is wrapped at its
outermost `(...)` or `[...]` list that has a comma: one element per line, with
the closing bracket on its own line (nested lists wrap the same way while a line
is still too long; a line with no such list stays long). Runs of blank lines
collapse to one, blank lines right after `{`, `(`, `[` or before `}`, `)`, `]`
are removed, the dominant line ending and any UTF-8 BOM are kept, and the output
ends with exactly one newline. Formatting is idempotent.

A file with syntax errors is left untouched and reported as `VEL9002` (the
command then exits with code 1). Writing is the default (`--write` states it
explicitly); `--check` writes nothing, lists the unformatted files and exits
with code 1 (`VEL9003`), which suits CI. The two options cannot be combined:

```text
vela fmt src --check
```

## Linting and the REPL

`vela vet <file|package>` compiles the program and then runs the linter over
its syntax tree, reporting style and correctness warnings with the normal
diagnostic rendering. It exits 0 when there is nothing to report;
`--deny-warnings` turns any finding into exit code 1 for CI.

`vela repl` starts an interactive session. Every submission is appended to
the session source, the whole source is recompiled, and the program runs, so
earlier declarations stay in scope; a submission that stops compiling is
rolled back. Unbalanced braces continue on the next line (`....` prompt).
Session commands are `:help`, `:show` (print the accepted source), `:reset`,
and `:quit` / `:exit`. End of input also leaves the session.

## Documentation

`vela doc` turns validated `///` and `/** */` comments into Markdown API pages.
Given a file it documents that file; given a directory it documents every
`.vela` file below it. By default it writes one page per source file plus an
`index.md` under `docs/api`; `--output` selects another directory, or a single
combined file when the path ends in `.md`. `@param`, `@returns`, and `@throws`
become structured sections, signatures are copied verbatim from source, and
declarations marked `@doc(hidden)` are omitted. A file with parse errors stops
the command with exit code 1.

## Package publishing

- **pack** reads `vela.toml`, validates the version as SemVer 2.0 and writes
  `<name>.<version>.vpkg` under `artifacts/` (or `--output`). `--version`
  publishes another version than the manifest's. The archive has the sources,
  the license, the readme and icon that the manifest names, and a `vpkg.json`
  with a SHA-256 hash per file. The finished archive is checked with the rules
  of the registry. Fixed timestamps make repeated packs byte-identical.
- **login** stores an API key for a registry source in
  `~/.vela/credentials.json`. The key comes from the `VELA_API_KEY` environment
  variable, standard input, or a hidden interactive prompt. The file is encrypted
  for the current user on Windows, and only the owner can read it on Linux and
  macOS. The older option `--api-key` still works, but other users of the computer
  can read the arguments of a program.
- **push** uploads a `.vpkg` archive. A source ending in `.json` is a service
  index whose `PackagePublish` resource, on the same origin, receives the
  upload. Any other URL is used directly. A registry without that resource is
  read-only. Uploads need HTTPS outside loopback.
- **logout** removes the stored credential for a source.

`vela package source <url>` sets your default registry, `none` removes it, and
without an argument the command prints it. A command uses `--source`, then
`VELA_REGISTRY_SOURCE`, then that default. There is no built-in registry.
`VELA_HOME` moves the whole `~/.vela` directory.

## Source-library registries

- **trust** pins the root of a signed registry when it matches `--fingerprint`.
  Without a fingerprint it prints the one that the registry serves, pins nothing
  and exits with code 2.
- **search** lists the matching packages with their newest version and every
  published version. On a static feed the filter runs on your computer.
- **add** downloads the newest version in the range with its dependencies,
  writes `name = { version = "...", source = "..." }` into `vela.toml`, and
  records the exact versions in `vela.lock`. Without a range it writes the newest
  version and the ones compatible with it, such as `^1.2.0`. If a step fails, both files stay
  unchanged. `VELA_CACHE_DIR` overrides the cache root.
- **restore**, in a project or with its directory, downloads everything in
  `vela.lock`. Run it after cloning. It refuses an archive whose SHA-256 is not the
  one in the lock. What the cache already has is checked against the lock, and the
  registry is not asked about it. `--offline` never asks a registry: it fails when
  the cache does not have a package. With `--locked` it fails instead of changing the lock, also when
  the lock is missing or has no hash for an archive. With a package name it
  downloads only that package, and `--version` takes a range.
- **remove** deletes the declaration and rewrites the lock; the cache copy
  stays for other projects.
- **update** moves every dependency to the newest version in its range. With a
  name and `--version`, it moves one dependency to a new range. It also refuses
  another archive for the locked version.
- **outdated** compares the locked version, the newest one in the range and the
  newest published one.

A project uses one version of each package: the newest one that the application
and all its dependencies accept. When one of them decides the version of another
one, the command says so. When no version is good for all, the error names two
packages that exclude each other.
[Publish and consume packages](/guides/publish-packages) shows the commands in
order.

### Restore and trust

A signed registry is trusted only through an explicit root, whose fingerprint or
file you obtained through an independently authenticated channel:

```sh
vela package trust --source https://packages.example/v3/index.json --fingerprint 3f1c...e09a
vela package restore acme.math --version '^1.0.0' --source https://packages.example/v3/index.json --trusted-root ./trusted-root.json
```

Either command pins the root per source under `~/.vela/trust`
(`VELA_TRUST_DIR` relocates it, `VELA_TUF_ROOT` supplies the root without the
flag), so later commands need neither option. `add`, `restore` and `update`
accept `--trusted-root` and `--allow-unsigned`. Without any source, `add`,
`restore` and `search` use a `registry` directory when there is one. Signed
root rotations are verified step by step, metadata rollback is rejected, and
cached archives are re-verified before reuse. Deleting the trust records
means provisioning a current trusted root again. Trust on first use exists
only as the explicit opt-in `VELA_TRUST_ON_FIRST_USE=1` (plus
`VELA_ALLOW_INSECURE_TOFU=1` for plain HTTP beyond loopback).

For a development registry without signed metadata, pass `--allow-unsigned`
(or `VELA_ALLOW_UNSIGNED=1`) explicitly. It cannot be combined with
`--trusted-root` and never downgrades a source that already has trust
established, nor a registry serving partial or malformed TUF metadata.

## Editor support

`vela-lsp` is a Language Server Protocol server for Vela. The installers, the
portable archives, and `eng/install-local.ps1` / `eng/install-local.sh` put it
next to `vela` (as a Native AOT binary) and on the `PATH`; point your editor at
`vela-lsp --stdio` for `.vela` files.

`vela-lsp --check-file <path>` prints a file's diagnostics as JSON instead.

Besides diagnostics, the server provides:

- **Hover** with the declaration, type, and `///` documentation of a symbol.
- **Go to definition**, **find references**, and **document highlight**.
- **Completion**: after `.`, the members of the receiver's type (including
  `self.`); elsewhere, keywords and the symbols in scope.
- **Rename** with prepare support: rewrites the declaration and every use,
  including named arguments such as `Point(x: 1)`. Keywords, built-ins, invalid
  identifiers, and documents with syntax errors are rejected.
- **Document symbols** for the outline.
- **Signature help** while typing a call, tracking the active parameter.
- **Code actions**: quick fixes for out-of-range integer literals (`VEL3008`),
  unused bindings (`VELW005`), and never-reassigned `var` bindings (`VELW006`),
  plus a format-document source action.
- **Inlay hints** with inferred types for unannotated local bindings.
- **Semantic tokens** and document formatting backed by `vela fmt`.

Positions use UTF-16. Each document version is compiled once and shared by
diagnostics and requests; while a document does not parse, completion and
navigation keep using its last successful analysis.

`vela-dap --stdio` is a Debug Adapter Protocol server, installed next to `vela`
in the same way as `vela-lsp`. Its launch configuration takes `program` (a `.vela` file or package directory), optional `args`, `cwd`,
`stopOnEntry`, and `velaPath`; it launches through `vela run` with statement
hooks and provides breakpoints, continue/step, pause, and stack traces. While
stopped it serves a bounded snapshot of the visible variables (collections,
tuples, records, `Option`/`Result`) and read-only evaluation of literals and
variable paths such as `user.scores[1]`; calls and operators are never
executed. See the [debugging guide](/guides/debugging).
