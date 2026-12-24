---
title: "Native libraries, LLVM and WebAssembly"
description: "Call Vela from C and C++, run the portable subset on WebAssembly, and compare it with a managed NuGet application."
---

# Native libraries, LLVM and WebAssembly

Start at the [repository root](./#setup). These PowerShell examples use a Windows x64 developer shell with Clang, Clang++ and a native linker. Put the tools on `PATH`. For Wasm add `wasm-ld` and Node.js.

## Export a calculation to C++ {#cpp}

::: code-group

<<< @/../examples/integration/arithmetic.vela [arithmetic.vela]

<<< @/../examples/integration/arithmetic.cpp [arithmetic.cpp]

:::

~~~powershell
$source = 'examples/integration/arithmetic.vela'
vela portable $source --target llvm --output artifacts/llvm
vela portable $source --target object --output artifacts/math
clang++ -std=c++17 -Iartifacts/math examples/integration/arithmetic.cpp artifacts/math/arithmetic.obj -o artifacts/math/caller.exe
& ./artifacts/math/caller.exe
~~~

Find `vela_total` in the LLVM output and generated header. The caller passes `10`, `4` and `3` and prints `37`. It also checks that `vela_main()` returns zero. Use `.o` and an executable path appropriate for the host on Linux.

## Return nested records and manage a callback {#callback}

~~~powershell
$control = 'examples/integration/portable-control.vela'
$out = 'artifacts/obj'
vela portable $control --target object --output $out
clang -std=c17 "-I$out" examples/integration/portable-control.c "$out/portable-control.obj" -o "$out/control.exe"
& "./$out/control.exe"
~~~

::: code-group

<<< @/../examples/integration/portable-control.vela [portable-control.vela]

<<< @/../examples/integration/portable-control.c [portable-control.c]

:::

Read `invoice` alongside `VelaInvoke_invoice`. The C client supplies the callback and its context. It checks 10,000 calls, one release and rejection of a later invocation. Expect the success line beginning `C ABI passed`. Use the generated header for the exact type layout.

## Exchange records with a callback from several threads {#callback-records}

::: info Since Vela 0.8.0
In version 0.7.0 a callback uses only numbers and `Bool`, and one thread at a time can call a binding.
:::

A shop knows its prices and its stock. Vela decides the discount and the total. The callback receives a `Line` and returns an `Offer`, both as complete C structures.

~~~powershell
$shop = 'examples/integration/callbacks.vela'
vela portable $shop --target object --output $out
clang -std=c17 "-I$out" examples/integration/callbacks.c "$out/callbacks.obj" -o "$out/shop.exe"
& "./$out/shop.exe"
~~~

::: code-group

<<< @/../examples/integration/callbacks.vela [callbacks.vela]

<<< @/../examples/integration/callbacks.c [callbacks.c]

:::

Expect `800000 calls from 8 threads used records in both directions.` On Linux use `.o` and add `-pthread`. The program also releases a binding from its own callback, which returns `false`, and releases it once when no call is running.

Keep these rules in your client:

- Bind the record that a callback returns with `let` before you read a field, as `let offer = ask(line, discount);` does.
- The threads share the context. Protect it if a callback changes it.
- Give each thread its own binding when calls are short. Eight threads made 40 million calls per second through one binding and about 580 million through eight. The computer had 24 logical processors and ran Linux.

For `public ffi fn` libraries, compare [building and consuming a shared library](./native-library) with [buffer release and binary upgrades](../overview/next#ffi). `vela abi-check` compares two manifests. A compatible signature does not guarantee the same behavior.

## Run a Wasm module and a WASI command {#portable}

~~~powershell
$control = 'examples/integration/portable-control.vela'
vela portable $control --target wasm32 --output artifacts/wasm
vela portable $control --target wasi --output artifacts/wasi
node eng/tests/portable-control.mjs artifacts/wasm/portable-control.wasm artifacts/wasi/portable-control.wasm
~~~

The [Node test](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/eng/tests/portable-control.mjs) calls the reactor exports, inspects memory and runs the WASI command. It checks invalid output pointers and arithmetic boundaries too. For a visible app with controls, build [Stockroom with `--target web`](../overview/platforms#web).

## Use NuGet and the managed browser runtime {#managed}

::: code-group

<<< @/../examples/integration/managed/vela.toml [vela.toml]

<<< @/../examples/integration/managed/src/main.vela [main.vela]

:::

~~~powershell
$pkg = 'examples/integration/managed'
vela test $pkg
vela run $pkg
~~~

The example pins `Humanizer.Core` and invokes a static overload with two arguments. `EnglishPlural` checks that `task` becomes `tasks`. Retain the provided lockfiles. With the .NET WebAssembly tooling and Node.js installed, publish the same package for the browser.

~~~powershell
vela publish examples/integration/managed --target browser-wasm --output artifacts/browser
node artifacts/browser/vela-main.js
~~~

Expect `tasks` again. A managed build ships a runtime. The portable backend accepts a smaller language subset. For new dependency versions, review the changes made by `nuget-lock` for each target. See [browser AOT and native adapter requirements](../overview/next#adapters).

## Inspect ownership and compiler representations {#ownership}

~~~sh
vela vet examples/integration/resources.vela --deny-warnings
vela run examples/integration/loans.vela
vela run examples/integration/ownership.vela
vela ir examples/integration/loans.vela --target hir
vela ir examples/integration/loans.vela --target mir
~~~

::: code-group

<<< @/../examples/integration/resources.vela [resources.vela]

<<< @/../examples/integration/loans.vela [loans.vela]

<<< @/../examples/integration/ownership.vela [ownership.vela]

:::

The stream moves to `owner`. A mutable loan writes four bytes and ends before the two shared loans. Once both readers leave scope, the owner prints `Vela`. In MIR look for `cleanup=True` and `Branch`. Compare the inventory example with [the exact limits on lifetime analysis](../overview/next#loans).
