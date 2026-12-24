---
title: Install
description: Put vela on your PATH from source or a GitHub release.
---

# Install Vela

Run `vela doctor` to check the SDK, signed catalog, adapters and C++ linker. [Verify the global installation](/overview/support#global).

Download [Vela 0.12.0](https://github.com/stescobedo92/VelaMiniCompiler/releases/tag/v0.12.0). Choose the installer or the full portable archive for your platform. Keep the runtime folders beside the compiler. Check the version before running the [example projects](../examples/#setup).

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

## C++ linker for native builds {#native-linker}

`vela run`, `vela test` and `vela build --mode framework-dependent` need only the .NET SDK. A native build (`vela build` without a mode) also needs the C++ linker of your system:

| System | What to install |
| --- | --- |
| Windows | [Build Tools for Visual Studio](https://visualstudio.microsoft.com/downloads/) or any edition of Visual Studio, with the workload **Desktop development with C++** |
| Debian and Ubuntu | `sudo apt-get install clang` |
| Fedora and RHEL | `sudo dnf install clang` |
| Alpine | `sudo apk add clang build-base` |
| macOS | `xcode-select --install` |

On Windows you can install it from a terminal of the administrator:

```powershell
winget install -e --id Microsoft.VisualStudio.BuildTools --override "--passive --wait --add Microsoft.VisualStudio.Workload.VCTools --includeRecommended"
```

To build for `win-arm64`, add the component **MSVC Build Tools for ARM64** too. You do not need a developer terminal: Vela finds Visual Studio by itself. `vela doctor` prints the linker and fails when there is none.

## Prerequisites for building from source

- .NET SDK pinned by `global.json` (currently 10.0.201)
- The [C++ linker](#native-linker) of your system
