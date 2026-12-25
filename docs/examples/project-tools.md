---
title: "From a CLI to a tested package"
description: "Pass arguments, load configuration, capture logs, consume a native library and verify a local registry."
---

# From a CLI to a tested package

Keep the [0.13.0 repository layout](./#setup). These manifests use relative paths to `packages/`. Copying `main.vela` alone leaves those dependencies unresolved.

## Parse arguments and log a request {#cli}

~~~sh
vela run examples/packages/vela-cli-app -- --help
vela run examples/packages/vela-cli-app -- --name Ada --json
~~~

::: code-group

<<< @/../examples/packages/vela-cli-app/vela.toml [vela.toml]

<<< @/../examples/packages/vela-cli-app/src/main.vela [main.vela]

:::

The separator `--` passes the remaining arguments to the application. Look for `"logger":"greet"` and `"name":"Ada"` on the same JSON line. The timestamp varies. Drop `--name Ada` to use the default, `Vela`. Try `--name` without a value to take the error branch.

## Check configuration and filter logs {#config}

~~~sh
vela run examples/packages/vela-std-app
vela run examples/packages/vela-logging-app
~~~

::: code-group

<<< @/../examples/packages/vela-std-app/vela.toml [std.toml]

<<< @/../examples/packages/vela-std-app/src/main.vela [config.vela]

<<< @/../examples/packages/vela-logging-app/vela.toml [logging.toml]

<<< @/../examples/packages/vela-logging-app/src/main.vela [log.vela]

:::

The labels distinguish tabs. Keep `vela.toml` and `src/main.vela` as the file names in each package. The first program verifies `retries = 3`, then prints the working directory. The second adds a job field, emits a demonstration warning and records `"result":"ok"`. The [runtime probe](./files-and-processes#process) combines both styles with file cleanup.

## Consume and distribute libraries {#packages}

This pair uses a native library. Install the [native tools](../guides/targets) for the host and use `build`. On Windows x64 run the commands from a Visual Studio developer shell.

~~~powershell
vela build examples/packages/vela-app --output artifacts/math
& ./artifacts/math/main.exe
~~~

::: code-group

<<< @/../examples/packages/vela-math/vela.toml [vela-math/vela.toml]

<<< @/../examples/packages/vela-math/src/lib.vela [lib.vela]

<<< @/../examples/packages/vela-app/vela.toml [vela-app/vela.toml]

<<< @/../examples/packages/vela-app/src/main.vela [main.vela]

:::

The caller checks the label and prints `42`. Keep the library beside the executable. Invoking `vela run` directly on this consumer yields `VEL9000`. For a .NET reference, follow [the NuGet example](./native-targets#managed).

### Restore a local source library {#registry}

Use a fresh checkout and PowerShell 7. This exercise replaces `examples/registry-dogfood/registry-data`. The repository script uses the test project to package `dogfood.lib` and generate signed local metadata with a disposable key. This exercise needs the .NET SDK.

::: code-group

<<< @/../examples/registry-dogfood/package/vela.toml [vela.toml]

<<< @/../examples/registry-dogfood/package/src/lib.vela [lib.vela]

:::

~~~powershell
pwsh -NoProfile -File examples/registry-dogfood/pack-registry.ps1
$folder = (Resolve-Path examples/registry-dogfood/registry-data).Path
$source = ([Uri]::new($folder)).AbsoluteUri
vela package restore dogfood.lib --version 0.1.0 --source $source --trusted-root "$folder/tuf/root.json"
~~~

Use the generated root only for this local exercise. For a remote registry, obtain its initial root through an independent trusted channel. Follow [the package lifecycle](./package-flow) for adding and updating references and [registry trust](../registry-security) for key rotation.

## Verify, inspect and measure {#checks}

Use [the stock project](../overview/modulos) and [the Tasks API](../overview/tareas) together. The workspace runs each member in its own directory.

~~~sh
vela workspace check examples/packages
vela workspace test examples/packages
vela fmt examples/packages/stock --check
vela vet examples/packages/stock --deny-warnings
vela test examples/packages/stock --coverage
vela doc examples/packages/stock --output inventory.md
vela bench examples/integration/arithmetic.vela
vela profile examples/integration/arithmetic.vela
~~~

Expect every workspace member to pass, including two inventory tests and three API tests. The inventory coverage report measures executed statements. The benchmark and profile vary by machine. Use `vela test examples/packages/stock --watch` in a dedicated terminal and stop with Ctrl+C.

For an editor check, open the stock package in an LSP client configured for `vela-lsp --stdio`. Navigate from `stock.reserve` to its definition and preview a rename across files. Continue with [breakpoints and inspection](./debug-session), [test filters](../guides/testing) and the [CLI reference](../reference/cli).
