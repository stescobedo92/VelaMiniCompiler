---
title: "Projects, modules and tests"
description: "Build a multi-file inventory CLI, enforce visibility, run tests on save and check two packages in a workspace."
---

# Projects, modules and tests

::: info Development compiler
This page uses the [stock project on master](https://github.com/stescobedo92/VelaMiniCompiler/tree/master/examples/packages/stock). Use the repository CLI to try it alongside an existing Vela 0.5.0 installation.
:::

## Set up the CLI {#preparar-la-cli}
Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) that matches the repository's `global.json`. Run the following in PowerShell. If you already have a checkout, start in the repository root and skip the first two commands.

~~~powershell
git clone https://github.com/stescobedo92/VelaMiniCompiler.git
Set-Location VelaMiniCompiler
dotnet build Vela.slnx -c Release
$vela = (Resolve-Path 'src/Vela.Cli/bin/Release/net10.0/vela.dll').Path
dotnet $vela doctor
~~~

In Bash, set `vela="$PWD/src/Vela.Cli/bin/Release/net10.0/vela.dll"` and use `dotnet "$vela"`. The diagnostic command locates the SDK, signed catalog and runtime projects. For [Native AOT](/guides/targets), also verify the linker and native tools on the build host.

## Reserve inventory {#construir-una-reserva-de-inventario}
The [stock package](https://github.com/stescobedo92/VelaMiniCompiler/tree/master/examples/packages/stock) accepts a reservation up to the current quantity. Reserving every available unit returns `Some(0)`. An invalid reservation returns `None`. Callers can distinguish an empty warehouse from a rejected request.

### 1. Declare the package {#_1-declarar-el-paquete}
The `examples/packages/stock/vela.toml` manifest specifies the entry point.

<<< @/../examples/packages/stock/vela.toml

### 2. Isolate the rules {#_2-separar-las-reglas}
The module in `src/inventory/rules.vela` exposes a public function. Its quantity check stays private to the file.

<<< @/../examples/packages/stock/src/inventory/rules.vela

### 3. Import the rules {#_3-importar-y-usar-las-reglas}
The `stock` alias in `src/main.vela` is local to the file. Reserving five units out of twelve prints `7`.

<<< @/../examples/packages/stock/src/main.vela

### 4. Test the limits {#_4-especificar-los-limites-con-pruebas}
The cases in `tests/reservations.vela` cover the exact limit, excess, zero and negative quantities.

<<< @/../examples/packages/stock/tests/reservations.vela

Run these commands from the repository root.

~~~powershell
dotnet $vela check examples/packages/stock
dotnet $vela run examples/packages/stock
dotnet $vela test examples/packages/stock
dotnet $vela test examples/packages/stock --watch
~~~

The last command repeats the tests on save. Press `Ctrl+C` to stop. The compiler reuses syntax for files with unchanged text and offsets. It checks references and types on each run.

## File discovery {#como-se-resuelven-los-archivos}
| Input | Compilation units |
| --- | --- |
| A `.vela` file | That file alone. Useful for standalone scripts. |
| Directory with `vela.toml` | Source dependencies and `.vela` files under `src/`, including subdirectories. |
| `test` on the package directory | Also includes the root package's `tests/`. The runner skips dependency tests. |
| Library | Uses `src/lib.vela` as its entry point and discovers the rest of `src/`. |

Files have a deterministic order with the entry point last. Parsing happens separately for each file. A closing brace in another file cannot balance a missing brace. Discovery skips links, directories with their own `vela.toml`, dot-prefixed names and the `bin`, `obj`, `target` and `artifacts` directories.

::: warning Migrating from 0.5.0
Move drafts and duplicate functions out of `src/` before building. Pass the package directory to include the inventory module. Passing `src/main.vela` directly compiles only the entry point.
:::

## Visibility and limits {#visibilidad-y-limites}
| Declaration | Access |
| --- | --- |
| `private` | Only the declaring file. |
| `internal` | Other files in the same package, with an import where needed. |
| `public` | Files and source packages that import the module. |
| No modifier | Package scope in an explicit module. Files without a module retain earlier conventions. |

A file declares at most one `module`. Multiple files can contribute to the same module. Functions in different modules can share names. Use `include name as alias` and `alias.function_name()` to call across modules. Types and constants still require unique names across a compilation. Standard library and external package aliases keep their shared compilation scope. A `public` function needs a separate [native ABI](/guides/native-interop) export to be callable from C.

In a copy, replace `stock.reserve(12, 5)` with `stock.valid(5)`. Expect `VEL3043` in the caller. Cycles produce `VEL3042` and an unknown operation in an imported module produces `VEL3044`.

## Check multiple projects {#verificar-varios-proyectos}
The `examples/packages/vela.workspace.json` file groups inventory and the [Tasks API](./tareas).

<<< @/../examples/packages/vela.workspace.json

~~~powershell
dotnet $vela workspace check examples/packages
dotnet $vela workspace test examples/packages
dotnet $vela workspace build examples/packages --mode framework-dependent
~~~

Members run sequentially in declaration order. Each retains its manifest, lockfile, working directory and output. Use relative paths with `/` separators. The command rejects absolute paths, links, `..` segments and duplicate package names. A failed build or test in a member fails the command.
