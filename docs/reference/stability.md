---
title: "Stability policy"
description: "What Vela 1.x keeps compatible, how versions are numbered, how a function is retired and how long each version gets fixes."
---

# Stability policy

A program that builds with Vela 1.0 and uses only stable parts builds and behaves the same with every 1.x version. The [exceptions](#exceptions) are few and listed here.

::: warning In force from 1.0
Vela is still at 0.x, where a minor version can break a program. Read the [changelog](../release/changelog) before you upgrade. The [conditions for 1.0](#conditions) are not met yet.
:::

## What is stable {#levels}

Each public part has one of three levels. Anything that this documentation does not describe is internal.

- **Stable:** no incompatible change in any 1.x version.
- **Preliminary:** you can use it, but a minor version can change it. The changelog explains the change.
- **Internal:** any version can change it without notice.

| Area | Stable | Preliminary | Internal |
| --- | --- | --- | --- |
| Language | The [grammar](../language/grammar) and the [contracts](../language/specification), with the memory model and the checks | Borrowing rules of `vela.core.ownership`, and the portable LLVM profile | Generated C#, HIR, MIR and the text of `vela ir` |
| Diagnostics | The meaning of each `VEL`, `VELW`, `L` and `P` code | | Wording, colours and order of the messages |
| CLI | Commands and options of the [reference](./cli) (except the preliminary ones), documented `VELA_*` variables and exit codes | `ir`, `portable`, `profile`, `bench`, `repl`, `analyze` and the options that only the [performance guide](../guides/performance-tuning) describes | Text for people, and the contents of the build cache |
| Packages | `vela.toml`, `vela.lock` versions 1 and 2, `.vpkg` format 1, version ranges and signature checks | Routes and administration of `vela-registry` | Contents of `~/.vela/cache` |
| Native interop | ABI v2 and v3 of `public ffi fn`, which only grow | Callbacks and records of the portable profile | The .NET API of the compiler and runtime assemblies |
| Targets | Windows x64, Linux x64, macOS ARM64 and macOS x64 | Web, Android, Linux ARM64, WebAssembly, WASI, `kernel-x86`, `realtime-x86` and `realtime-avr` | |

### Core modules {#modules}

A stable module keeps the signature, the kind of failure and the documented behaviour of each function.

| Level | Modules |
| --- | --- |
| Stable | `vela.core`, `vela.concurrent`, and in `vela.core`: `bytes`, `console`, `crypto`, `date`, `di`, `encoding`, `env`, `http`, `io`, `json`, `math`, `postgres`, `random`, `regex`, `secret`, `sqlite`, `stream`, `system`, `tcp`, `text`, `time`, `uuid` |
| Preliminary | In `vela.core`: `app`, `duckdb`, `graphql`, `grpc`, `gui`, `nuget`, `ownership`, `parallel`, `simd`, `xml`, `yaml` |

A preliminary module becomes stable in a minor version after six months without incompatible changes, once its open limits are solved or accepted. A stable module never goes back to preliminary within 1.x.

Stable describes compatibility, not maturity. Read [what has been tested](../overview/produccion) before you deploy. The `vela.std.*` packages have their own version numbers and are outside this policy.

## Version numbers {#versions}

From 1.0, Vela follows [Semantic Versioning](https://semver.org/). The compiler, the runtime and the core modules share one number.

| Version | Can include | Cannot include |
| --- | --- | --- |
| Patch, 1.2.**3** | Corrections, including security ones | New functions, new warnings, format changes |
| Minor, 1.**3**.0 | New syntax, functions, options and warnings. Changes to preliminary parts. Deprecations. An announced change of .NET version. | Removing or changing a stable part |
| Major, **2**.0.0 | Removing deprecated parts and other incompatible changes, with a migration guide | Incompatible changes without documentation |

A minor version also follows these rules:

- A new keyword is contextual, as `with` is today.
- A new warning does not stop a build. With `vela vet --deny-warnings`, a minor version can report new warnings.
- `vela fmt` changes its result only in a minor or major version, because `vela fmt --check` depends on it.
- When a file format changes, the new compiler still reads the old one. From 1.0, an older compiler refuses the new format and names the reason.
- Speed and the size of programs are not part of the policy.

### Exceptions {#exceptions}

An incompatible change enters 1.x only for one of these reasons. The changelog marks it **Breaking** and explains how to adapt a program.

1. **Security.** The problem cannot be closed without a change of behaviour.
2. **An error against the documentation.** The compiler or a module did something other than what its contract says.
3. **An invalid program.** It worked by chance, for example with a [data race](../language/specification#memory).

## How a function is retired {#deprecation}

A stable function never disappears within 1.x. Syntax, CLI options and keys of `vela.toml` follow the same steps.

1. **Replacement.** The new form is already stable.
2. **Warning.** A minor version deprecates the old form. The compiler reports `VELW002` with the replacement, and the documentation and the changelog repeat it.
3. **Both work.** The old form keeps working and gets corrections for the rest of 1.x.
4. **Removal.** The next major version removes it, at least six months after the warning was published.

A preliminary function can change in any minor version. When possible, one version warns before it is removed.

`http.request_get`, `http.request_get_async` and `http.client_post` will be deprecated before 1.0, because they return the body of an error as if it were an answer. Use `request_get_detailed`, `request_get_detailed_async` and `request_send`, in that order.

## Supported versions {#support}

| Version | Corrections | Security | Until |
| --- | --- | --- | --- |
| Latest 1.x minor | Yes | Yes | The next minor version |
| Previous 1.x minor | No | Yes | 3 months after the next one |
| Last 1.x, once 2.0 exists | Severe ones | Yes | 12 months after 2.0, or when its .NET version loses support, if earlier |
| 0.x, once 1.0 exists | No | No | The day of 1.0 |

Before 1.0, only the latest version gets fixes. [Report a vulnerability](https://github.com/stescobedo92/VelaMiniCompiler/security/policy) in private.

### .NET {#dotnet}

Vela uses .NET 10, which Microsoft supports [until November 14, 2028](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core). A 1.x minor version can move to a newer LTS version, announced six months before. A Vela version gets no fixes after its .NET version loses support.

## Conditions for 1.0 {#conditions}

Vela 1.0 has no date. It is published when all of this is true:

- The compiler can mark a core function as deprecated or preliminary, and `vela vet --deny-warnings` fails when a program uses one.
- `vela.toml` can name the oldest Vela version that a project accepts.
- The compiler refuses a newer `vela.lock` or `.vpkg` format with a clear message.
- Tests run programs of every version since 0.8.1, compare their results and detect a changed signature in a stable module.
- Native libraries pass the upgrade test on each stable target.
- Each open limit of a stable module is solved or accepted in writing.
- 60 days and two versions pass without an incompatible change to a stable part.
- An HTTP service with SQLite runs for 30 days without failures or growing memory.
- Somebody outside the project reviews `crypto`, `http` and package verification, and no severe finding stays open.

Signed installers are not a condition. The release notes say when they are not signed.
