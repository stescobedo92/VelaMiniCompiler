---
title: Install
description: Put vela on your PATH from source or a GitHub release.
---

# Install Vela

Run `vela doctor` to check the SDK, signed catalog and adapters. [Verify the global installation](/overview/support#global).

Download [Vela 0.7.0](https://github.com/stescobedo92/VelaMiniCompiler/releases/tag/v0.7.0). Choose the installer or the full portable archive for your platform. Keep the runtime folders beside the compiler. Check the version before running the [example projects](../examples/#setup).

~~~sh
vela --version
vela doctor
~~~

## Local developer install (recommended while hacking)

From a clone of this repository:

```powershell
pwsh -File .\eng\install-local.ps1
```

```bash
./eng/install-local.sh
```

Windows publishes under `%LOCALAPPDATA%\Vela\bin`. macOS/Linux use
`~/.local/lib/vela` with a symlink at `~/.local/bin/vela`. Open a new terminal,
then:

```bash
vela --help
```

## Release installers

Tag releases publish platform artifacts from GitHub Actions:

| Platform | Packages |
| --- | --- |
| Windows | `.msi`, graphical `-setup.exe`, portable `.zip` |
| macOS | `.pkg`, `.dmg`, portable `.tar.gz` |
| Linux | `.deb`, `.rpm`, portable `.tar.gz` |

The distribution includes `runtime/`, UI, HTTP, gRPC, SQLite, PostgreSQL, DuckDB and YAML adapters, the capability catalog and `global.json`.

See [Installers & signing](/release/installers) for credentials and PATH layout.

## Prerequisites for building from source

- .NET SDK pinned by `global.json` (currently 10.0.201)
- Native AOT toolchain on the host when publishing native binaries
