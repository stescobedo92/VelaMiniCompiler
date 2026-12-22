---
title: "Projects, modules and tests"
description: "Build a multi-file inventory CLI, enforce visibility, run tests on save and check two packages in a workspace."
---

# Projects, modules and tests

::: info Vela 0.7.0
Use the [tagged examples](../examples/#setup) to keep the packages and compiler in sync. With an installed 0.7.0 CLI, replace `dotnet $vela` with `vela`. The steps below also work from a local build.
:::

## Set up the CLI {#preparar-la-cli}
Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) that matches the repository's `global.json`. Run the following in PowerShell. If you already have a checkout, start in the repository root and skip the first two commands.

~~~powershell
git clone --branch v0.7.0 https://github.com/stescobedo92/VelaMiniCompiler.git
Set-Location VelaMiniCompiler
dotnet build Vela.slnx -c Release
$vela = (Resolve-Path 'src/Vela.Cli/bin/Release/net10.0/vela.dll').Path
dotnet $vela doctor
~~~

In Bash, set `vela="$PWD/src/Vela.Cli/bin/Release/net10.0/vela.dll"` and use `dotnet "$vela"`. The diagnostic command locates the SDK, signed catalog and runtime projects. For [Native AOT](/guides/targets), also verify the linker and native tools on the build host.

## Reserve inventory {#construir-una-reserva-de-inventario}
The [stock package](https://github.com/stescobedo92/VelaMiniCompiler/tree/v0.7.0/examples/packages/stock) accepts a reservation up to the current quantity. Reserving every available unit returns `Some(0)`. An invalid reservation returns `None`. Callers can distinguish an empty warehouse from a rejected request.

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

The last command repeats tests on save. Press `Ctrl+C` to exit. Review [cache reuse and rename scope](./development#projects) and the example of member visibility.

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

A file declares at most one `module`. Multiple files can contribute to the same module. Functions in different modules can share names. Use `include name as alias` and `alias.function_name()` to call across modules. [Types and constants](#type-namespaces) follow the same rule after version 0.7.0. Standard library and external package aliases keep their shared compilation scope. A `public` function needs a separate [native ABI](/guides/native-interop) export to be callable from C.

In a copy, replace `stock.reserve(12, 5)` with `stock.valid(5)`. Expect `VEL3043` in the caller. Cycles produce `VEL3042` and an unknown operation in an imported module produces `VEL3044`.

## Reuse a type name in several modules {#type-namespaces}
::: info After Vela 0.7.0
This section needs a CLI built from the current source. Version 0.7.0 requires type and constant names to be unique across a compilation, and its tag does not contain this example.
:::

The `examples/packages/orders` package has two records called `Item`. One is a line of a sales order and the other counts units on a warehouse shelf. Each module also declares its own `Status` and `LIMIT`.

<<< @/../examples/packages/orders/src/sales/orders.vela

<<< @/../examples/packages/orders/src/warehouse/stock.vela

The `checkout` module imports both and names each type through its alias.

<<< @/../examples/packages/orders/src/checkout.vela

<<< @/../examples/packages/orders/src/main.vela

<<< @/../examples/packages/orders/tests/checkout.vela

~~~powershell
dotnet $vela run examples/packages/orders
dotnet $vela test examples/packages/orders
~~~

The program prints the total in cents, the shelf and the sum of both limits. Three tests pass.

~~~text
9980
Item { product = Keyboard, units = 7 }
110
~~~

| You write | The compiler uses |
| --- | --- |
| `Item` in a module that declares it | That declaration, even if an import exports another `Item`. |
| `Item` when one import exports it | The imported declaration. |
| `Item` when two imports export it | None. `VEL3050` suggests `orders.Item` and `stock.Item`. |
| `stock.Item`, `stock.LIMIT`, `stock.Status.SoldOut` | The declaration in the module behind the alias. |
| `case Accepted` or `case Status.Accepted` | The enum of the value in the `match`. The module is optional. |
| `calendar.Date` | The `Date` declared by `calendar`. Outside that module, `Date` alone is still the built-in type. |

In a copy, replace `stock.Item("Keyboard", 7)` with `Item("Keyboard", 7)` in `main.vela`. The first error is `VEL3050`. A `private` type does not cause ambiguity in other files. Two types with the same name in one module produce `VEL3000`. OpenAPI schemas use `module.Name` as the title only for names that several modules share.

## Check multiple projects {#verificar-varios-proyectos}
The `examples/packages/vela.workspace.json` file groups inventory, [orders](#type-namespaces) and the [Tasks API](./tareas).

<<< @/../examples/packages/vela.workspace.json

~~~powershell
dotnet $vela workspace check examples/packages
dotnet $vela workspace test examples/packages
dotnet $vela workspace build examples/packages --mode framework-dependent
~~~

Members run sequentially in declaration order. Each retains its manifest, lockfile, working directory and output. Use relative paths with `/` separators. The command rejects absolute paths, links, `..` segments and duplicate package names. A failed build or test in a member fails the command.
