---
title: "Vela 0.6.0 from source to deployment"
description: "Repeat the checked SQL, incremental compilation, NuGet, LLVM, C, C++, browser, WASI and runtime checks in Vela 0.6.0."
---

# Vela 0.6.0 from source to deployment

Use the [0.6.0 distribution](https://github.com/stescobedo92/VelaMiniCompiler/releases/tag/v0.6.0) with the matching [example sources](https://github.com/stescobedo92/VelaMiniCompiler/tree/v0.6.0/examples/integration). Choose an installer or full archive to get the adapters. Start at the repository root with the .NET 10 SDK available. The first command should print `vela 0.6.0`.

~~~powershell
vela --version
cd examples/integration
vela test checked-sql.vela
vela test analytics.vela
vela test standard-data.vela
vela run config.vela
vela vet resources.vela --deny-warnings
vela run resources.vela
~~~

These checks use disposable data. For the [Tasks API](./tareas), use its separate working directory and database. The first four programs exercise three local test files and a configuration reader. The resource example completes without a warning.

## SQL contracts and migrations {#sql}

The following ticket service declares two tables, creates them in memory and binds parameters by record field order. The returned records use column names, including aliases. Change `g.id = $1` to `g.name = $1` in the paginated query and run `vela check checked-sql.vela`. Expect `VEL3047` because the parameter is an integer and `name` is text. Restore the comparison before running the test again.

<<< @/_archive/v0.6.0/checked-sql.vela

| Operation | Contract |
| --- | --- |
| `create_table<T>` | Create the table named by `@table` if absent. Only scalar public fields are supported. Existing tables are left intact. |
| `query_checked<T>` | A literal projection, aliases, inner equality joins, comparisons joined by `AND`, `COUNT(*)`, `GROUP BY`, `ORDER BY` and optional bound `LIMIT` and `OFFSET`. The parameter record is optional for unfiltered queries. |
| `execute_checked` | One literal `INSERT` with named columns and positional values, or an `UPDATE` or `DELETE` with a mandatory filter. |
| `select_range`, `select_join`, `group_count` | Inclusive `min_` and `max_` bounds, `left_` and `right_` fields and a `Long` count. |
| `query_checked_async` and `execute_checked_async` | Same contracts with a final cancellation handle. The provider determines which work can run asynchronously. |

The compiler compares SQL with the declared schema offline. It cannot detect a renamed production column until the real database executes the query. Match the provider's identifier casing and quote mixed-case names. Keep dialect-specific SQL in `query_many` or `execute_typed` with bound values. Never concatenate request data into SQL.

SQLite, PostgreSQL and DuckDB share a migration journal. Use ordered files such as `001.sql` and `001.down.sql`. One transaction covers a pending batch and its history. `revert` undoes the highest applied filename. Keep transaction control outside the scripts. SQLite uses a write transaction, PostgreSQL acquires a transaction advisory lock and DuckDB coordinates migration writers within the process. The SQLite test rolls back a failed batch and repeats startup from four connections. [Run PostgreSQL separately](./support#transactions).

## Binary data and configuration {#data}

`stream.read_async` returns at most 16 MiB per call. Short reads are valid and zero bytes indicate EOF. The vectorized dot product widens products before summing into `Long`. The two byte sequences must be the same length.

<<< @/../examples/integration/standard-data.vela

`yaml.get` reads flat mappings. `yaml.get_path` adds nested maps and zero-based sequence indices, separated by dots. Lookup is bounded to 32 levels and one document of at most 1,048,576 characters. Duplicate keys, explicit tags and anchors fail validation. A missing or invalid value returns `None`.

<<< @/_archive/v0.6.0/config.vela

On a Windows x64 machine with the [native toolchain](/guides/targets), run `vela publish config.vela --target win-x64 --mode native-aot --output target/config` and then `./target/config/config.exe`. The native executable prints `Vela`. YAML joins [HTTP and SQLite](./development#aot) on this path. GUI, gRPC, PostgreSQL, DuckDB and managed NuGet packages still use the framework when AOT is requested.

## Dependency changes and profiling {#build}

~~~powershell
vela watch ../packages/vela-cli-app
~~~

Save a source file in a referenced local package. Watch reports both the number of watched roots and reused function bodies. It follows changes through callers and reuses independent code when earlier files change size. Edits to shared types, imports and constants may force a full pass. The cache is session-local. Since version 0.8.0, [bodies are tracked one by one and stored between commands](./development#body-cache). Each generated project has its own SDK output tree, so parallel builds do not write intermediate files into the installed runtime. Debugging, profiling, coverage and semantic indexing visit the bodies they instrument. Stop with Ctrl+C.

`vela bench ../packages/tasks-api` alternates 20 full and cached passes and compares their generated code. `--check` requires a 25% reduction in compiler-thread allocation on the chosen workload. CI uses 513 functions. The time measurements exclude disk I/O and SDK compilation. `vela profile portable-control.vela` reports invocation counts and inclusive wall time per function on stderr, including nested calls and suspended time. Adding those times together double-counts nested work.

## Reproducible NuGet builds {#lock}

~~~powershell
vela nuget-lock managed
vela test managed
vela nuget-lock managed --target win-x64
vela publish managed --target win-x64 --mode framework-dependent
~~~

Run the first and third commands when approving a graph change. Commit `vela.nuget.lock.json` and a `vela.nuget.<rid>.lock.json` for each publish target. The SDK checks direct and transitive package versions and content hashes. Since version 0.9.0 the first `run`, `test` or `build` of a target creates its missing lock and says so. With `--locked`, which suits CI, the command fails instead. An existing lock is always enforced: a stale version produces `NU1004`. Review changes before refreshing the lock. The separate `vela.lock` tracks Vela packages.

## LLVM, C and C++ {#portable}

Install Clang and a target linker. The portable front end binds declarations and lexical scopes to typed expressions (HIR). Lowering builds blocks with explicit branches and single-assignment values (MIR). Constant folding preserves overflow checks. The LLVM writer emits guards before unsafe division and shifts. The ordinary .NET path still has its own semantic and emission pipeline.

<<< @/_archive/v0.6.0/portable-control.vela

~~~powershell
$source = 'portable-control.vela'
vela run $source
vela portable $source --target llvm --output target/ir
vela portable $source --target object --output target/obj
vela portable $source --target native --output target/bin
vela build $source --target wasm32 --output target/web
vela build $source --target wasi --output target/wasi
node ../../eng/tests/portable-control.mjs target/web/portable-control.wasm target/wasi/portable-control.wasm
~~~

The ABI passes `Int`, `UInt`, `Long`, `Float`, `Double` and `Bool` by value. The generated header includes a wrapper for a flat record. It expands the fields in declaration order, so the caller retains ownership. No allocator or pointer crosses this boundary. Use a Visual Studio developer shell on Windows. On Linux replace `.obj` with `.o` and remove the executable suffix.

<<< @/_archive/v0.6.0/portable-control.c

~~~powershell
clang -std=c17 -Itarget/obj portable-control.c target/obj/portable-control.obj -o target/check.exe
./target/check.exe
clang++ -std=c++17 -x c++ -Itarget/obj portable-control.c -x none target/obj/portable-control.obj -o target/check-cpp.exe
./target/check-cpp.exe
~~~

The portable program accepts scalar arguments, flat record parameters, locals, assignment, function calls, `if`, `while`, `break`, `continue` and assertions. It rejects managed adapters and heap collections. A native or WASI entry point must be `fn main() -> Int`. Integer overflow, invalid shift counts, zero divisors and non-finite floating arithmetic results trap.

## Browser and WASI {#wasm}

Serve `target/web` over local HTTP and run the following in that page's browser console. The expected results are an empty import list, `11` and `6000000000n`. JavaScript uses `BigInt` for WebAssembly `i64`.

~~~js
const bytes = await (await fetch('./portable-control.wasm')).arrayBuffer()
const { module, instance } = await WebAssembly.instantiate(bytes)
console.log(WebAssembly.Module.imports(module))
console.log(instance.exports.vela_subtotal(5))
console.log(instance.exports.vela_twice(3000000000n))
~~~

The [Node test](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.6.0/eng/tests/portable-control.mjs) checks 1,000 inputs and seven trap conditions. The WASI Preview 1 command imports only `proc_exit` and exits with zero. `vela portable` chooses this backend explicitly. The single-file aliases shown above also select it with no explicit mode and with `VELA_WASM_EXPERIMENTAL` unset. The experimental .NET workload is a separate path. These results cover this allocation-free subset.

## Stream ownership {#resources}

<<< @/../examples/integration/resources.vela

Insert `io.rewind(file)` after `read_then_release(file)` and run `vela vet resources.vela --deny-warnings`. The analyzer follows the deferred call to `release` and reports `VET1004`. `VET1005` flags returning a stream scheduled for closure. `VET1006` flags a possible close along a branch or loop. These checks cover immutable aliases and direct positional calls with identifiable closing functions. They do not prove lifetimes through every closure, concurrent task or foreign pointer.

## Release checks {#verify}

Run from the repository root with release history available.

~~~powershell
dotnet build Vela.slnx -c Release
dotnet test Vela.slnx -c Release --no-build
pwsh ./eng/tests/development.ps1
pwsh ./eng/tests/release-06.ps1
pwsh ./eng/tests/compatibility.ps1
~~~

The compatibility check compares 36 source examples from 0.4.0 and 40 from 0.5.0. Each version contains an intentionally invalid example that must still produce `VEL3004`. This tests source diagnostics. See the [roadmap](./evolucion) and [production evidence](./produccion) for the remaining limits.
