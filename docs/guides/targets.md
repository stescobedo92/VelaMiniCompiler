---
title: Targets and publishing
description: Publish modes, runtime identifiers, friendly aliases, and the WebAssembly opt-in.
---

# Targets and publishing

`vela build` publishes through the .NET SDK with three modes:

| Mode | Flag | Output |
| --- | --- | --- |
| Native AOT (default) | `--mode native-aot` | Self-contained native executable |
| Single file | `--mode single-file` | Self-contained single-file executable |
| Framework-dependent | `--mode framework-dependent` | Requires the .NET runtime |

When a program imports the GUI, HTTP, gRPC, SQLite or PostgreSQL adapter, a
Native AOT request for that application falls back to framework-dependent
publishing. GraphQL also activates the HTTP adapter. A platform-specific
executable name alone does not establish that the artifact is self-contained.
See [the deployment checklist](/overview/produccion).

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
