---
title: Debugging with vela-dap
description: Breakpoints, stepping, variable inspection, and read-only evaluation over the Debug Adapter Protocol.
---

# Debugging with vela-dap

`vela-dap --stdio` is a Debug Adapter Protocol server. It launches your
program through `vela run` with statement hooks compiled in; the program
connects back over an authenticated loopback channel and stops at breakpoints
or statement by statement while stepping.

The installers, the portable archives, and `eng/install-local.ps1` /
`eng/install-local.sh` put `vela-dap` next to `vela`. The installers and the
scripts also make it available on the `PATH`; on macOS and Linux the script links
it in `~/.local/bin`, which must already be on your `PATH`. If your installation is older and
has no `vela-dap`, build it from the repository with one of those scripts.

## Launch configuration

Any DAP client can drive the adapter with a configuration like:

```json
{
  "type": "vela",
  "request": "launch",
  "name": "Run current file",
  "program": "${file}",
  "args": [],
  "stopOnEntry": false
}
```

| Key | Meaning |
| --- | --- |
| `program` | A `.vela` file or a package directory (required) |
| `args` | Arguments forwarded to the program after `--` |
| `cwd` | Working directory (defaults to the program directory) |
| `stopOnEntry` | Stop at the first statement |
| `velaPath` | Explicit `vela` executable (defaults to `VELA_PATH`, an adjacent binary, then `PATH`). A name without a folder is searched beside the adapter and in `PATH` |

## What you can inspect

While stopped, the adapter serves a bounded snapshot of the bindings visible
at that statement: locals, parameters, loop and pattern variables, with
collections, tuples, records, and `Option`/`Result` expanded up to 50
children and three levels deep. Values are captured lazily at the stop, so
running code pays no formatting cost.

Evaluation is read-only by design. Hover and watch accept literals and
variable paths — nothing that could mutate the debuggee:

```text
scores[1]        -> 9 (Int)
user.scores[0]   -> 7 (Int)
user.name        -> "Ana" (Text)
user.reset()     -> rejected: calls and operators are not executed
```

## A failure without a debugger {#backtrace}

A program that fails writes one line with the message and the source location. Set `VELA_BACKTRACE` to `1` to add the stack trace of .NET. See [Handle failures](./failures#uncaught).

## Session safety

Each launch generates a per-session token (`VELA_DEBUG_TOKEN`) that the
debuggee must present when it connects back, with time-bounded connect and
handshake. Another local process cannot impersonate your program, and DAP
frames over 16 MiB are rejected before allocation. If the protocol ever
breaks mid-session, the runtime hook disables itself instead of hanging or
crashing the program being debugged.

::: info
No official editor extension ships yet; configure your client's custom
debugger command as `vela-dap --stdio`. The
[debug session example](/examples/debug-session) walks a full transcript.
:::
