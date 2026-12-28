---
title: Targets and publishing
description: Publish modes, runtime identifiers, friendly aliases, and the WebAssembly opt-in.
---

# Targets and publishing

[Compare Wasm, WASI and the managed browser runtime](../examples/native-targets#portable).

See [application and firmware targets](/overview/platforms) for desktop, browser, Android, Multiboot and ATmega2560 examples using the local CLI.

See [Native AOT, NuGet and compressed sites](/overview/next#targets).

`vela build` publishes through the .NET SDK with three modes:

| Mode | Flag | Output |
| --- | --- | --- |
| Native AOT (default) | `--mode native-aot` | Self-contained native executable |
| Single file | `--mode single-file` | Self-contained single-file executable |
| Framework-dependent | `--mode framework-dependent` | Requires the .NET runtime |

`--mode native-aot` produces a native executable or reports failure. See the [tested adapters](/overview/next#adapters), [deployment checklist](/overview/produccion) and [portable records and callbacks](/overview/next#ffi).

## Speed, size and processor {#native-options}

A native build prefers speed. Two options change what the native compiler does:

| Option | Effect |
| --- | --- |
| `--optimize speed` | The default. The program is about a tenth larger than without a preference |
| `--optimize size` | The smallest program. Its loops call short functions instead of expanding them |
| `--cpu x86-64-v3` | Uses AVX2 and the other instructions of processors made since about 2015. Loops over arrays of numbers gain most |
| `--cpu x86-64-v4` | Also uses AVX-512 |
| `--cpu native` | Uses everything that the processor of this computer has |

```sh
vela build . --cpu x86-64-v3
```

Without `--cpu` the program runs on any processor of the target. With it, the program stops when it starts on an older processor, and says that the processor does not have the instructions. Choose it only when you know where the program will run.

A program that uses the .NET runtime adapts to the processor by itself, so these options need `--mode native-aot`, which is the default except with `vela.core.http` and other [adapters](/overview/next#adapters).

## Runtime identifiers and aliases

`--target` accepts .NET runtime identifiers (`win-x64`, `linux-arm64`, …)
plus the friendly aliases `windows`, `linux`, `macos`, `wasm`, `wasm32`, and
`wasi`. `vela targets` lists the known catalog and whether Native AOT can
publish each target from the current host:

```powershell
vela targets
vela build . --target windows
vela build . --target linux-x64 --mode framework-dependent
```

Native AOT does not cross operating systems: a cross-OS request fails early
with an actionable message instead of a linker error. Build on a matching
host (or CI matrix leg), or use a portable publish mode. Shared-library file
names follow the target RID, including `.dylib` on macOS.

## WebAssembly (experimental)

Wasm targets stay behind two gates: the experimental .NET WebAssembly
workload must be installed and `VELA_WASM_EXPERIMENTAL=1` must be set. They
exist for evaluation today; desktop and server RIDs are the supported
publishing surface.

## Incremental builds

`run` and `build` keep per-program workspaces in the [build cache](/reference/cli).
When the generated code, project file, `global.json`, linked runtime sources,
and outputs are unchanged, the SDK is not invoked at all. `vela clean`
deletes that cache, and `vela watch` turns the same incremental check into a
save-driven loop.

With a single file, no explicit mode and no experimental opt-in, `vela build file.vela --target wasm32` and `--target wasi` use Clang. Use [the portable examples](/overview/release-06#wasm) to distinguish this path from the experimental .NET workload. YAML also supports [native publishing](/overview/release-06#data).
