---
title: "Development examples"
description: "Run and inspect the web, database, tooling, interop and portable compiler examples on master."
---

# Development examples

Use the [development CLI](./modulos#preparar-la-cli) from the same checkout as the examples. The [roadmap](./evolucion) separates working paths from open release criteria. All commands start at the repository root unless a step changes directory.

~~~powershell
dotnet build Vela.slnx -c Release
$vela = (Resolve-Path src/Vela.Cli/bin/Release/net10.0/vela.dll).Path
dotnet $vela doctor
dotnet $vela workspace test examples/packages
pwsh -NoProfile -File eng/tests/development.ps1
~~~

Expect five workspace tests, eight development tests, a benchmark, a profiled run and an LLVM module. The first build restores NuGet packages. The [PostgreSQL test](./support#transactions) uses a separate database connection. The native and WebAssembly checks below also require Clang.

## Visibility, editor and incremental builds {#projects}

A private member belongs to its declaring type. An internal member stays inside its package. Public fields and methods are accessible through the visible type. Private fields still have positional constructor arguments. Keep fields in a public JSON or SQL contract public. The following program returns 12 through a public method. Replacing `item.total()` with `item.price()` produces `VEL3043`.

<<< @/../examples/integration/record-methods.vela

Open `examples/packages/stock` with `vela-lsp --stdio`. From the call to `stock.reserve`, jump to the definition, find references and preview a rename. Open buffers take priority over disk contents. Inspect the edits before applying them. Project analysis resolves symbols within the package. It does not refactor arbitrary external dependencies.

Watch mode caches unchanged syntax and selected single-return functions. It invalidates callers transitively by identifier. Changed imports, data declarations or uncertain dependencies require more work. A changed file offset also forces a reparse. Debugging, coverage and semantic indexing walk the full body.

## Controllers and request policies {#web}

The test binds to a random loopback port. The synchronous filter returns 403 for item zero and the asynchronous filter rejects item one. Other requests reach the controller. Readiness returns 204. In the separate `main` entry point, provide a random secret of at least 32 UTF-8 bytes through `VELA_JWT_SECRET`. A missing secret stops startup.

<<< @/../examples/integration/web-pipeline.vela

For `GET /private/profile` on port 8093, a missing or invalid token yields 401. An authenticated caller without the `admin` role gets 403. A valid HS256 token with issuer `vela-demo`, audience `admin-api`, expiry and `role` set to `admin` gets 200. Supply tokens from your own trusted issuer. JWT applies to the entire configured server, including health and documentation endpoints. Use separate listeners when access rules differ.

Configure `http.use_tls(server, pfxPath, password)` before startup. Use HTTPS outside local tests. The CORS policy accepts a single exact origin. Rate limits use fixed windows per remote IP and return 429. `http.middleware` and `http.middleware_async` run in registration order on typed routes. The first response stops the chain. WebSockets handle bounded UTF-8 text messages. The [live transport tests](https://github.com/stescobedo92/VelaMiniCompiler/blob/master/tests/Vela.Http.Runtime.Tests/PipelineTests.cs) exercise TLS, authorization, origins, rate limits and fragmented frames.

## Nested JSON and typed SQL {#data}

Run `dotnet $vela test typed-data.vela` from `examples/integration`. Lists and non-generic records can nest. Required text is validated inside list elements too. Deserialization returns `None` for invalid input. Recursive types and private fields are rejected at compile time. The contract generator limits depth to 32 and visits up to 2,048 schema nodes. `Option` fields remain outside this contract.

<<< @/../examples/integration/typed-data.vela

Parameters bind in declaration order to `$1`, `$2` and so on. The compiler checks record fields. The SQLite and PostgreSQL tests send `Uuid`, `Date` and `Bytes` as parameters and read them back without converting the result to JSON. The provider checks SQL and the reader verifies column names and values at runtime. Use aliases matching the result record exactly. `query_one` rejects a second row. `query_many` materializes the result, so bound it in SQL. `select_where` builds a projection and equality predicates joined with `AND` from a literal table and a filter record. Use parameterized SQL for joins or ranges.

Pair each forward migration with its inverse. `migrate` ignores `*.down.sql`. On SQLite and PostgreSQL, `revert` selects the greatest applied filename in ordinal order and runs its inverse and history deletion in one transaction. Use zero-padded names, one migration writer and a tested backup. This example drops a table in a temporary database.

<<< @/../examples/integration/migrations/001_catalog.sql

<<< @/../examples/integration/migrations/001_catalog.down.sql

DuckDB supports typed local queries and transactions. This example reads a flat YAML mapping, rolls back a sale and then commits another. The YAML reader rejects aliases, tags, duplicate keys and nested collections. It accepts one document of up to 1,048,576 characters.

<<< @/../examples/integration/analytics.vela

## Dates, identifiers and bounded input {#language}

`Date` represents a calendar day without a time zone. `Uuid` accepts the dashed format. `Bytes` exposes immutable slices, strict UTF-8 conversion and Base64 JSON. Stream reads return up to 16 MiB per call and may be short. A zero-length block means end of stream. `simd.sum_bytes` uses wider lanes on compatible hardware and a scalar tail. Regular expressions use a non-backtracking engine with a 250 ms timeout. The XML reader disables DTD processing.

<<< @/../examples/integration/standard-data.vela

## Managed packages and compatibility {#nuget}

The root application opts into exact `x.y.z` NuGet versions. Only use trusted packages and feeds. Restore loads executable dependencies. The SDK checks the static method signature during `build`, `test` or `run`. A source-only `check` verifies the declared package and Vela scalar types. This example should print `tasks`.

<<< @/../examples/integration/managed/vela.toml

<<< @/../examples/integration/managed/src/main.vela

~~~powershell
dotnet $vela run examples/integration/managed
dotnet list Vela.slnx package --vulnerable --include-transitive
dotnet test Vela.slnx -c Release --no-build
~~~

The solution audit covers compiler dependencies. Generated applications with NuGet bindings also promote audit warnings to errors. Audit the deployed application and its feeds before a release. `vela.lock` does not pin the full transitive NuGet graph. Existing text parameters, direct HTTP handlers and the managed build path remain available.

## Benchmark and execution profile {#metrics}

~~~powershell
dotnet $vela bench examples/packages/tasks-api
dotnet $vela profile examples/integration/arithmetic.vela
~~~

`bench` reads sources once, warms up both paths and times 20 alternating samples per path. It compares generated code after each pass. Read the median, 95th percentile and mean bytes allocated on the compiler thread. Measurements omit SDK, restore and disk reads. `profile` runs the program with its real arguments and exit code. It separates compilation, SDK build and elapsed execution. CPU time and peak working set depend on the operating system. Record SDK, hardware and cache state when comparing results.

## Native AOT with HTTP and SQLite {#aot}

On a Windows x64 host with the [Native AOT prerequisites](/guides/targets), run the binary from the integration directory so it can read its migrations. It prints `typed data OK`. Distribute the complete output including the SQLite native library and supply migrations separately. GUI, gRPC, PostgreSQL, DuckDB, YAML and external NuGet bindings still select framework-dependent publishing for an AOT request.

~~~powershell
Push-Location examples/integration
dotnet $vela publish typed-data.vela --target win-x64 --output target/sqlite
& ./target/sqlite/typed-data.exe
Pop-Location
~~~

HTTP keeps the framework-dependent default. Pass `--mode native-aot` to publish the Tasks API as a native application. The first command below runs a disposable build on a random loopback port. It checks the OpenAPI array schema, inserts one task and reads it through the typed endpoint using a temporary database. The remaining commands build your copy. Run it from the application directory with the `migrations` folder available and port 8081 free.

~~~powershell
pwsh -NoProfile -File eng/tests/native-http.ps1
Push-Location examples/packages/tasks-api
dotnet $vela publish . --target win-x64 --mode native-aot --output target/native-http
& ./target/native-http/main.exe
Pop-Location
~~~

Open [Swagger UI](http://127.0.0.1:8081/swagger) and follow the [API walkthrough](./tareas). Stop the process with `Ctrl+C`. Native publishing includes a native SQLite library. Compare the entire deployment directory when evaluating [bundle sizes](./produccion#evidencia-de-esta-revision). Verify additional HTTP extensions and certificates on your own target.

## Portable integer subset {#portable}

The experimental `portable` command accepts one source file. Source checks precede a typed expression representation (HIR), single-assignment instructions (MIR), constant folding and LLVM IR emission. The managed backend still performs its own emission. Here is the grammar of the supported core. Parameter and argument lists can be empty. Function names are ASCII identifiers.

~~~text
module     = function, { function } ;
function   = [visibility], "fn", name, "(", [parameters], ")", "->", "Int", "{", {binding}, "return", expr, ";", "}" ;
visibility = "public" | "private" | "internal" ;
parameters = name, ":", "Int", { ",", name, ":", "Int" } ;
binding    = "let", name, [":", "Int"], "=", expr, ";" ;
expr       = product, { ("+" | "-"), product } ;
product    = atom, { "*", atom } ;
atom       = integer | name | name, "(", [expr, {",", expr}], ")" | "(", expr, ")" ;
~~~

Values are signed 32-bit integers. Operators at the same precedence associate to the left. Arguments are evaluated in order. Each local is initialized once. Overflow traps, including constant expressions outside the range. Only public functions and `main` are exported, under the `vela_` prefix. A native executable requires a parameterless `main`. Unsupported syntax fails compilation.

<<< @/../examples/integration/arithmetic.vela

Use Clang and the target linker on the path or set `VELA_CLANG` to the compiler executable. WebAssembly needs `wasm-ld` and Node.js for this check. In a Visual Studio x64 developer shell with LLVM tools, use the following commands.

~~~powershell
$src = 'examples/integration/arithmetic.vela'
$out = 'target/portable/check'
dotnet $vela portable $src --target llvm --output $out
dotnet $vela portable $src --target native --output $out
& "./$out/arithmetic.exe"
dotnet $vela portable $src --target object --output $out
clang++ -std=c++17 "-I$out" examples/integration/arithmetic.cpp "$out/arithmetic.obj" -o "$out/caller.exe"
& "./$out/caller.exe"
dotnet $vela portable $src --target wasm32 --output $out
node eng/tests/portable.mjs "$out/arithmetic.wasm"
~~~

The C header uses `int32_t` and C linkage. The C++ caller prints 37. On Linux, use `.o` for the object and `.out` for the executable. The WebAssembly test compares 1,000 calls with JavaScript arithmetic and verifies two overflow traps. It needs no filesystem or WASI imports. These checks cover the integer ABI only.

<<< @/../examples/integration/arithmetic.cpp

## Ownership evaluation {#ownership}

The portable subset copies integers by value. Managed `Bytes` slices share immutable memory. A stream owns a mutable cursor, and two local names can refer to the same cursor. Closing either name invalidates both. `vela vet --deny-warnings` reports `VET1004` for the final line below. Replace the explicit close with `defer stream.close(file)` to keep the handle alive until block exit.

~~~vela
include vela.core.stream as stream;
fn main() -> Void {
    let file = stream.memory();
    let alias = file;
    stream.close(alias);
    stream.rewind(file);
}
~~~

The check follows immutable aliases in a straight-line block. A Rust-style ownership guarantee would require a control-flow graph, move and borrow semantics, lifetime inference, checks at joins and explicit boundaries for FFI and asynchronous tasks. Until those rules cover every path, keep explicit cleanup and treat the diagnostic as advisory.
