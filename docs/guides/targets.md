---
title: Targets and publishing
description: Publish modes, runtime identifiers, friendly aliases, and the WebAssembly opt-in.
---

# Targets and publishing

See [application and firmware targets](/overview/platforms) for desktop, browser, Android, Multiboot and ATmega2560 examples using the local CLI.

For the development checkout see [Native AOT, NuGet and compressed sites](/overview/next#targets). The released feature set is described below.

`vela build` publishes through the .NET SDK with three modes:

| Mode | Flag | Output |
| --- | --- | --- |
| Native AOT (default) | `--mode native-aot` | Self-contained native executable |
| Single file | `--mode single-file` | Self-contained single-file executable |
| Framework-dependent | `--mode framework-dependent` | Requires the .NET runtime |

Vela 0.6.0 supports [Native AOT with HTTP and SQLite](/overview/development#aot). For HTTP, opt in with `--mode native-aot`. GUI, gRPC, PostgreSQL, DuckDB and NuGet bindings select framework-dependent mode when AOT is requested. Review the effective mode and [deployment checklist](/overview/produccion). The experimental [portable command](/overview/development#portable) emits LLVM, native objects and WebAssembly for six scalar types and flat record parameters.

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

`run` and `build` keep per-program workspaces in the system temp directory.
When the generated code, project file, `global.json`, linked runtime sources,
and outputs are unchanged, the SDK is not invoked at all. `vela clean`
deletes that cache, and `vela watch` turns the same incremental check into a
save-driven loop.

With a single file, no explicit mode and no experimental opt-in, `vela build file.vela --target wasm32` and `--target wasi` use Clang. Use [the portable examples](/overview/release-06#wasm) to distinguish this path from the experimental .NET workload. YAML also supports [native publishing](/overview/release-06#data).
