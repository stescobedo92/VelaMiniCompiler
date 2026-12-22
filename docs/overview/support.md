---
title: End-to-end checks
description: Reproduce the supported Vela workflows with the stock CLI, the Tasks API and a PostgreSQL integration test.
---

# End-to-end checks

Start at the [repository root](../examples/#setup) with Vela 0.7.0. Use `vela` for the installed CLI or [build the CLI](./modulos#preparar-la-cli) to define `$vela` and use `dotnet $vela`. Each check covers the stated case and environment.

| Verified feature | What to reproduce |
| --- | --- |
| ✅ Multi-file packages and modules | [Import inventory rules](./modulos) and reserve five units out of twelve. |
| ✅ `public`, `private` and `internal` | [Check allowed calls and rejected access](#modules) at file and package boundaries. |
| ✅ Workspaces | [Check and test every member](#cli) using a shared workspace manifest. |
| ✅ HTTP parameters and status codes | [Create, list, update and delete tasks](./tareas). Check `Location`, `201`, `204`, `400` and `404`. |
| ✅ Typed JSON | [Read and validate records](./tareas#contratos-de-entrada-y-salida). Reject missing, duplicated or unknown fields. |
| ✅ Swagger schemas and parameters | [Execute a request](#swagger) with a path or query parameter and inspect the indented response. |
| ✅ SQLite and PostgreSQL transactions | [Roll back an insert and commit another](#transactions) on each engine. |
| ✅ `doctor`, `publish` and `test --watch` | [Check the SDK, run a native executable and retest on save](#cli). |
| ✅ Updated global installation | [Locate the CLI outside the checkout](#global) and verify its runtime and adapters. |
| ✅ Members and editor | [Private methods and cross-file rename](./development#projects). |
| ✅ HTTP controllers | [Route, filter, health and transport checks](./development#web). |
| ✅ JSON and SQL | [Nested records, multiple rows, typed parameters and inverse migrations](./development#data). |
| ✅ Types and libraries | [Dates, UUID, bytes, SIMD, XML, regex](./development#language), [YAML and DuckDB](./development#data) and [NuGet](./development#nuget). |
| ✅ Verified targets | [HTTP and SQLite with Native AOT](./development#aot) and [six scalar types with C, C++, WebAssembly and WASI](./release-06#portable). |
| ✅ Data validation | [Round-trip nested data](../examples/data-formats) and [detect schema drift](../examples/sql-engines#drift) before a write. |
| ✅ HTTP transport | [Test authentication, CORS, rate limiting, TLS and WebSockets](../examples/http-pipeline#transport). |
| ✅ Libraries and portable targets | [Run the C/C++ callers, Wasm and WASI](../examples/native-targets). |
| ✅ Applications | [Observe the same state transition](./platforms#app) on Windows, in a browser and on an Android emulator. |
| 🧪 Experimental targets | [Boot the guest and verify the filter](./platforms#verify) on simulators. |

## Verify the global installation {#global}

After [installation](/getting-started/install), open a fresh PowerShell window outside the repository. Check the path before relying on an existing installation.

~~~powershell
(Get-Command vela.exe).Source
vela.exe doctor
~~~

On the Windows development installation, `vela.exe` resolves under `%LOCALAPPDATA%\Vela\bin`. The diagnostic output lists the SDK, signed catalog, runtime and adapters for HTTP, UI, gRPC, SQLite, PostgreSQL, DuckDB and YAML. Run the following examples with `dotnet $vela` to select the build you just made.

## Test module boundaries {#modules}

In a copy of [stock](./modulos), inspect `src/inventory/rules.vela` and its caller in `src/main.vela`.

<<< @/../examples/packages/stock/src/inventory/rules.vela

1. Run `dotnet $vela run examples/packages/stock`. The public call prints `7`.
2. Change `public fn reserve` to `internal fn reserve`. The caller belongs to the same package, so the program still prints `7`. A caller in another package gets `VEL3043`.
3. Restore the public declaration. Replace the caller's `match` block with `print(stock.valid(5));`. Checking the package reports `VEL3043` because `valid` is private to the rules file. Restore the caller before continuing.

The [compiler tests](https://github.com/stescobedo92/VelaMiniCompiler/blob/master/tests/Vela.Backend.Tests/ProjectTests.cs) verify the diagnostic location for both rejected calls, module cycles and name resolution.

## Run the workspace and publish the CLI {#cli}

~~~powershell
dotnet $vela doctor
dotnet $vela workspace check examples/packages
dotnet $vela workspace test examples/packages
dotnet $vela test examples/packages/stock --watch
~~~

Expect every member to finish with zero failures. Inventory runs two tests and the API runs three. Save a change to `stock/tests/reservations.vela` under `examples/packages` to trigger another test run. Press `Ctrl+C` to exit watch mode. On a Windows x64 build host with [Native AOT prerequisites](/guides/targets), publish and run the CLI.

~~~powershell
dotnet $vela publish examples/packages/stock --target win-x64
& .\examples\packages\stock\target\win-x64\release\bin\main.exe
~~~

The executable prints `7`. Verify the effective publishing mode separately for each application. The Tasks API defaults to a framework-dependent build. [Publish a native HTTP host](./development#aot) with `--mode native-aot`.

## Read a live Swagger response {#swagger}

~~~powershell
Set-Location examples/packages/tasks-api
dotnet $vela test . --coverage
dotnet $vela run .
~~~

Open [Swagger UI](http://127.0.0.1:8081/swagger) on the same computer. Execute `POST /tareas` with `{"titulo":"Revisar informe"}`. Open `GET /tareas`, choose **Try it out**, enter `1` for `limite` and select **Execute**. With a new database, **Response** shows the following array.

~~~json
[
  {
    "id": 1,
    "titulo": "Revisar informe",
    "estado": "pendiente"
  }
]
~~~

The UI applies two-space indentation to JSON objects and arrays. It preserves large integers, decimal precision and the original HTTP body. Plain text stays readable. Use the returned `id` in `GET /tareas/{id}`. Check the [OpenAPI document](http://127.0.0.1:8081/swagger/v1/swagger.json) for the integer parameter, array schema and success statuses. The [Tasks tutorial](./tareas) includes the dependency registrations, repository, migrations, error cases and full CRUD test.

## Verify both database engines {#transactions}

**SQLite** runs as part of `dotnet $vela test examples/packages/tasks-api` from the repository root. The [transaction test](./tareas#pruebas-ejecutables) uses an in-memory connection.

**PostgreSQL** requires a dedicated test database with permission to create temporary tables. Supply the connection string through the `VELA_TEST_POSTGRES` environment variable using your local secret manager. Keep it out of source control and logs. Run this from the repository root.

~~~powershell
dotnet $vela test examples/integration/postgres-transactions.vela
~~~

<<< @/../examples/integration/postgres-transactions.vela

The PostgreSQL 17.12 test binds a value containing an apostrophe, reads it as a record, verifies its absence after rollback and reads the committed row. The temporary table belongs to the session and disappears when that session ends. This test requires a live database and runs separately from the workspace.

## Remaining work {#next}

- 🟡 Extend incremental analysis and type namespaces. [Check editor and cache behavior](./development#projects).
- 🟡 Verify limits under sustained load and resource-specific authorization. [Run the HTTP policies](./development#web).
- 🟡 Detect drift from live schemas and verify failover. [Test declared schemas and migration rollback](./release-06#sql).

Review the [roadmap](./evolucion) and [production evidence](./produccion) before choosing a deployment target.
