---
title: "Vela 0.7.0 in practice"
description: "Run the local compiler against real databases, a native library, typed YAML and the browser."
---

# Vela 0.7.0 in practice

See [application and firmware targets](/overview/platforms) for desktop, browser, Android, Multiboot and ATmega2560 examples using the local CLI.

Install [Vela 0.7.0](https://github.com/stescobedo92/VelaMiniCompiler/releases/tag/v0.7.0) or build the [tagged source](https://github.com/stescobedo92/VelaMiniCompiler/tree/v0.7.0). See the [language contracts](../language/specification), [previous release](./release-06) and [known limits](./evolucion).

## Run this checkout {#build}

Start in the repository root with the .NET 10 SDK and PowerShell 7. This function selects the new compiler only for the current terminal.

~~~powershell
dotnet build Vela.slnx -c Release
$compiler = (Resolve-Path src/Vela.Cli/bin/Release/net10.0/vela.dll).Path
function Invoke-VelaLocal { & dotnet $compiler @args }
dotnet test Vela.slnx -c Release --no-build
./eng/tests/development.ps1
./eng/tests/compatibility.ps1
~~~

The first script runs the development examples, including error cases. The second checks 116 source examples from versions 0.4, 0.5 and 0.6 using Git history. The checkout must contain those three commits. The next sections show how to repeat individual checks. Native builds require the target's linker and compiler tools.

## 0.8 · Detect schema drift before writing {#data}

The compiler checks SQL literals against `@table`. At runtime, a checked statement inspects only the tables it references, including both sides of a join. The adapter uses the same connection and active transaction, even for async calls. It compares column names, normalized storage types and non-null constraints. Column order may differ. An extra column, a missing column or a mismatched type fails the check before issuing the statement. An empty result cannot hide a mismatch.

~~~powershell
Invoke-VelaLocal test examples/integration/checked-sql.vela
Push-Location examples/integration
try { Invoke-VelaLocal test analytics.vela } finally { Pop-Location }
~~~

Use `db.matches_table<T>(conn)` for a Boolean preflight. `create_table<T>` checks existing tables too. `execute_checked`, `query_checked`, their async forms and schema-aware query builders enforce these checks. Raw SQL and `execute_typed` do not. Catalog reads add work per statement. An explicit transaction and deployment coordination are still needed when concurrent DDL is possible. The comparison does not verify indexes, defaults, foreign keys or data values.

<<< @/../examples/integration/checked-sql.vela

### Recover an operation on another PostgreSQL server {#recovery}

Use `migrate_once(connectionString, directory, operationId)` or `revert_once`. Each operation snapshots the SQL files and records its ID, direction and script fingerprint with the migration history in the same transaction. A replay returns the saved Boolean result. Reusing an ID for different inputs fails. Use a fresh ID for a new deployment. Keep the receipts and the exact script bundle while retries are possible.

The adapter attempts up to three connections on transient errors. Supply a PostgreSQL host list for failover. The database must provide a single writable primary, durable replication and a stable search path. Keep transaction control and external side effects out of migration files. This mechanism cannot recover receipts lost by replication or reconcile two writable primaries. Application writes are never replayed automatically.

~~~powershell
./eng/tests/postgres-recovery.ps1 -PgBin 'C:\Program Files\PostgreSQL\17\bin'
~~~

The test creates two temporary, password-protected servers on loopback. It waits for WAL replay, stops the first server, promotes the replica and retries the operation. It then reverses the batch twice using the same ID and checks that a late replay cannot reinstall it. Use only disposable databases for the following example.

<<< @/../examples/integration/postgres-recovery.vela

## 0.9 · Inspect the compiler's intermediate representations {#ir}

~~~powershell
Invoke-VelaLocal ir examples/integration/loans.vela --target hir
Invoke-VelaLocal ir examples/integration/loans.vela --target mir
~~~

HIR identifies source operations and blocks. MIR groups instructions into regions and describes each value by opcode, operands, source position, conversion and type. C# and portable LLVM consume the same control plan, expression operations and resolved call targets. The C# generator still participates in type resolution. Portable lowering checks representability and emits its own machine instructions. The inspection format can change.

Try `ir examples/integration/portable-control.vela --target mir`. Look for `mixed`, the multiplication marked `as Double : Double` and `Select`. The conversion of `-8` to `Double` preserves the sign. The `extend` operation maps the largest `UInt` to `4294967295L`. The portable tests check both results.

## 1.0 and 1.1 · Check a native upgrade {#ffi}

~~~powershell
./eng/tests/native-abi.ps1
Invoke-VelaLocal portable examples/integration/portable-control.vela --target shared --output target/control
Invoke-VelaLocal publish examples/packages/vela-math --output target/math
Invoke-VelaLocal abi-check target/math/vela_math.velaabi.json target/math/vela_math.velaabi.json
~~~

Run the script from an x64 developer shell with Clang and `lib.exe` on Windows, or with Clang on Linux. It builds clients once against the 0.1.0 sample, adds an export, builds 0.2.0 and runs the same binaries again. Each client checks 10,000 text results. `abi-check` takes a baseline, then a candidate. Comparing a file to itself is a quick installation check. It verifies the manifest digest, identity, platform, filename, ABI version, existing symbols and ordered signatures. An additive export is allowed. A nonzero exit code blocks a breaking upgrade. Changes in behavior still require client tests.

A generated importer releases text, array and option results through the producer's `vela_buffer_release`. C callers can use `vela_buffer_drop(&value)`, which clears the original descriptor. Never free an alias of the same allocation.

<<< @/../examples/integration/abi-owner.c

The portable header declares child types first. `VelaCall_restock` returns a `Vela_Order` by value. Underneath, the export writes each leaf through an output pointer. A single-use callback lives for one invocation. For repeated calls, keep a `VelaBinding_invoice` at a stable address. Initialize it with `VelaEmpty_invoice`, register the context with `VelaBind_invoice`, call `VelaInvoke_invoice`, then call `VelaRelease_invoice` before unloading the library.

The client owns the binding. Never copy an active binding or throw across C. A release during a call returns false. In version 0.7.0 the client must also serialize the calls, and a call inside another one returns false. The C and C++ test calls the binding 10,000 times and checks that the context is released exactly once. This portable interface is separate from the `public ffi fn` status and buffer protocol. Clients were validated on Windows x64 and Linux x64. The CI matrix also runs the script on macOS.

::: info Since Vela 0.8.0
A callback can receive and return records, also nested ones. The header gives them to the client as C structures. Several threads can call one binding at the same time, a callback can call it again, and `VelaRelease_invoice` returns false until every call ends. This count costs 7 ns for each call: 10 ns instead of 3 ns in a test with one thread. See [records and threads in one example](../examples/native-targets#callback-records).
:::

<<< @/../examples/integration/portable-control.vela

<<< @/../examples/integration/portable-control.c

## 1.2 · Read typed YAML {#yaml}

~~~powershell
Invoke-VelaLocal run examples/integration/config.vela
~~~

`yaml.deserialize<T>(text)` returns `Option<T>`. The compiler generates readers for public, acyclic records, concrete generic records, lists, fixed arrays, `HashMap<Text, T>`, optional fields and scalar values. A missing or null optional field is `None`. Extra or repeated keys, missing required fields and invalid values reject the entire document. Quote numeric or Boolean text. The reader uses JSON-style decimal numbers, finite floats and common Boolean and null spellings. It accepts up to 1,048,576 UTF-16 code units and depth 32, and rejects complex keys.

::: info Since Vela 0.8.0
`yaml.deserialize_all<T>(text)` returns `Option<List<T>>` with a value for each document. The reader accepts aliases, the merge key `<<` and the tags `!!str`, `!!int`, `!!float`, `!!bool`, `!!null`, `!!map` and `!!seq`. Other tags reject the text, and no tag creates a type of the program. Aliases can add up to 1,048,576 nodes and characters to a text, so a small file cannot fill the memory. An alias cannot contain itself. See the [example with several documents](../examples/data-formats#yaml-documents).
:::

<<< @/../examples/integration/config.vela

## 1.3 · Browser and native applications {#targets}

~~~powershell
Invoke-VelaLocal publish examples/integration/config.vela --target browser-wasm --output target/web
node target/web/vela-main.js
Invoke-VelaLocal publish examples/integration/loans.vela --target browser-wasm --mode native-aot --output target/web-aot
Invoke-VelaLocal publish examples/language-foundations.vela --target browser-wasm --mode native-aot --output target/web-async
node target/web-async/vela-main.js
Invoke-VelaLocal publish examples/api-grpc.vela --mode native-aot --output target/rpc
Invoke-VelaLocal publish examples/integration/postgres-recovery.vela --mode native-aot --output target/recovery
~~~

Serve the complete directory over HTTP and open `index.html`. The `loans` program prints `Vela`. The launcher verifies the compressed `.bin` files and inflates them with `DecompressionStream`. Preserve filenames and serve JavaScript modules with the correct MIME type. Node 24 can also run the launcher. Browser AOT requires `wasm-tools` for the selected SDK. The compiler verifies that the SDK linked LLVM bitcode.

On Windows x64 the published `loans` AOT site shrank from 10.50 MiB to about 2.43 MiB after optimizing the link and shipping a single compressed copy of each module. Size varies with the SDK and application. This measure excludes runtime memory. Browser-compatible NuGet packages can run here. Desktop UI, server and database adapters and native libraries require other targets.

Use a dedicated site output directory. When publishing again, Vela preserves unrelated files and checks the digests of generated assets. A local edit to a file that needs replacement stops publication. Cleanup removes only unchanged, obsolete files in `_framework` recorded in the local cache.

The `target/web-async` site invokes a class through an async interface. Expect `42`, `finally` and `deferred cleanup` in order. Check the same output in a browser and Node.

<<< @/../examples/language-foundations.vela

On Windows x64, `target/rpc/api-grpc.exe` starts a local HTTP/2 service and calls it. Use `-NativeApp ./target/recovery/postgres-recovery.exe` with the PostgreSQL script above. Validate each target separately.

With `wasm-tools`, Clang and Node 24, run `./eng/tests/browser-aot.ps1` to check the 3 MiB budget for `loans`, reject a modified module and verify application LLVM.

### Adapters and dependencies {#adapters}

An explicit `--mode native-aot` must generate native code or fail. Automatic mode may choose the shared runtime. The script checks DuckDB and the UI in headless mode. To inspect the window, run the executable without `VELA_UI_HEADLESS`. The text grid displays a single read-only column. Ship the native DuckDB library beside the executable. The test reads 4,105 rows and also checks UUID, date, decimal, Boolean and byte values.

~~~powershell
./eng/tests/native-adapters.ps1
$package = "examples/integration/managed"
Invoke-VelaLocal nuget-lock $package --target win-x64 --mode native-aot
Invoke-VelaLocal publish $package --target win-x64 --mode native-aot --output target/native-package
Invoke-VelaLocal nuget-lock $package --target browser-wasm
Invoke-VelaLocal publish $package --target browser-wasm --output target/web-package
node target/web-package/vela-main.js
~~~

On Linux x64 use `linux-x64` in both native commands. This produced the same result as on Windows x64. The Humanizer example should print `tasks`. Generate the lock with the same target, mode and SDK used to publish. Review the dependency graph before accepting a new lock. Packages that rely on runtime code generation can fail AOT compilation.

Both variants ran in Chrome and Node.js with SDK 10.0.403. The Humanizer site occupied 2.95 MiB in managed mode and 3.13 MiB with AOT. To test AOT, add `--mode native-aot` to both the lock and publish commands for `browser-wasm`. Size savings depend on the application.

<<< @/../examples/integration/analytics.vela

## 2.0 · LLVM, ownership and loans {#loans}

~~~powershell
Invoke-VelaLocal run examples/integration/loans.vela
Invoke-VelaLocal run examples/integration/ownership.vela
Invoke-VelaLocal ir examples/language-foundations.vela --target bitcode --output target/bitcode
Invoke-VelaLocal ir examples/language-foundations.vela --target llvm --output target/ir
Invoke-VelaLocal portable examples/integration/portable-control.vela --target llvm
Invoke-VelaLocal portable examples/integration/portable-control.vela --target wasm32
~~~

A function opts into stream checks by calling `move`, `borrow` or `borrow_mut`. A move invalidates the old binding. Multiple shared loans may observe length. A read moves the cursor and requires exclusive access. A loan ends at its block boundary. Replacing `write_label(writer)` with `write_label(owner)` in the example must trigger `VEL3048`. The checker rejects closure captures, escaping loans and conflicting paths conservatively. Loans propagate into synchronous functions with `ByteStream` parameters, including recursive calls. Change `borrow_mut(owner)` to `borrow(owner)` to get a compile-time error at the write inside `write_label`. It does not establish Rust lifetime guarantees across arbitrary types or callees.

<<< @/../examples/integration/loans.vela

`vela.core.ownership` requires a fresh instance or collection. `borrow` allows scalar field or element reads, `borrow_mut` allows writes and `move` invalidates the old name. Unlike stream loans, aggregate loans expire after the last use in their region. Move `receive(editor, 3)` after `mem.move(stock)` to produce `VEL3049`. The diagnostic also blocks writes through shared loans, captures and escapes in checked functions. This profile is opt-in. Ordinary managed objects retain reference semantics.

<<< @/../examples/integration/ownership.vela

`ir --target bitcode` retains the application module from the WebAssembly AOT pipeline. `ir --target llvm` uses Clang to render it as text. Both require `wasm-tools`. The example uses interfaces, classes, async functions and cleanup. The module depends on the runtime and the rest of the WebAssembly link. For a binary without that runtime, `portable --target llvm` supports scalar operations, loops, dispatch, calls, nested input and output records and callbacks. A zero step or an invoked null callback traps.
