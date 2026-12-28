---
title: "Reports, messages and local tools"
description: "Read and write files, convert text, check message integrity and capture the result of an external command."
---

# Reports, messages and local tools

Start in a [fresh example checkout](./#setup). The programs below use the current working directory or create their own temporary workspace.

## Persist a report or discard temporary files {#files}

The first program **creates or replaces** `vela-report.json` in the working directory. Run it where that filename is free. It writes a JSON object, reads it back and prints `Vela: valid`. The class receives the title and the result of the syntax check. For untrusted input, [validate the complete record](./data-formats) before reading its fields.

~~~sh
vela run examples/file-json-report.vela
vela run examples/io-workspace.vela
~~~

::: code-group

<<< @/../examples/file-json-report.vela [file-json-report.vela]

<<< @/../examples/io-workspace.vela [io-workspace.vela]

:::

The second program appends `complete` and counts one file. The byte count can change with line endings. `defer` schedules removal of the temporary directory when the function exits.

## Transform text and verify a message {#message}

~~~sh
vela run examples/core-text-math.vela
vela run examples/secure-message.vela
~~~

::: code-group

<<< @/../examples/core-text-math.vela [core-text-math.vela]

<<< @/../examples/secure-message.vela [secure-message.vela]

:::

The first three results are `VELA`, `42` and `9`. The random sample and elapsed milliseconds vary. Without `VELA_SAMPLE` the environment label is `local`. The trimmed string has length `12`.

The second example computes the same HMAC twice, checks equality and reads ID `42`. Its last line, `64`, counts bytes in the hexadecimal text. The printed prefix and the literal key are demonstration values. A receiver must compare the full supplied tag against the tag of the agreed bytes. Keep application keys outside source files.

## Bound a child process {#process}

~~~sh
vela run examples/system-exec.vela
vela run examples/packages/vela-server-tool -- --json
~~~

::: code-group

<<< @/../examples/system-exec.vela [system-exec.vela]

<<< @/../examples/packages/vela-server-tool/vela.toml [vela.toml]

<<< @/../examples/packages/vela-server-tool/src/main.vela [main.vela]

:::

Compare the printed version with `dotnet --version` in the same directory. The first program resolves the executable on `PATH`, supplies separate arguments and caps the run at five seconds and 65,536 output bytes. It returns `1` for a missing executable, `2` on timeout and `3` on truncation. Otherwise it forwards the child exit code.

The time limit includes the output. A program can end and leave a process in the background that keeps the output open. Then `system.exec` waits until the limit. The result has `timed_out` set to `true`, `exit_code` set to `-1` and what was written until then. That process can continue. To start one without waiting, send its output and its errors to a file. If the program itself is still running at the limit, ending it can take one second more. On a server with all its threads busy, a process that ends in time can also have `timed_out`, without all of its output, when no thread was free to read it.

The package adds [CLI parsing and structured logging](./project-tools). The reported path belongs to a temporary directory that is removed on return. Use a trusted executable in a controlled search path.
