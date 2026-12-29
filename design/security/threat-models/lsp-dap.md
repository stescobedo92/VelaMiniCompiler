# Threat model: language server and debug adapter

Scope: `src/Vela.LanguageServer` (`vela-lsp`), `src/Vela.DebugAdapter` (`vela-dap`), `src/Vela.Runtime/VelaDebugger.cs` (the statement hook linked into debug builds).

## What it protects
The developer's machine while an editor talks to `vela-lsp` over stdio and `vela-dap` debugs a program. Opening or editing a file must not run, build or restore anything or read outside the workspace. The debug channel runs on loopback and must admit only the intended debuggee.

## Who can attack and from where
| Entry point | Trust boundary | Attacker |
| --- | --- | --- |
| A workspace folder / `.vela` file opened in the editor | file/folder → language server | hostile file or repo author |
| LSP messages on stdio (headers, framing, JSON) | editor → `vela-lsp` | a malformed/huge message |
| The loopback debug TCP port before authentication | any local process → `vela-dap` | another local user |
| DAP `launch`/`setBreakpoints`/`evaluate` requests | the editor (trusted) → adapter | the IDE itself |
| `VELA_DEBUG_PORT`/`VELA_DEBUG_TOKEN` env of the debuggee | adapter → debuggee | — |

## Threats and controls
| Threat | STRIDE | Control (file:line) | Test | State |
| --- | --- | --- | --- | --- |
| Opening a folder runs/builds/restores code | Elevation | LSP only reads nearest `vela.toml` (`src`,`tests`), no restore/build; skips symlinks & dotfiles; refuses UNC (`LspServer.Projects.cs:19`) | `VelaWorkspaceTests` | covered |
| A file needs much more time or memory than its size suggests | DoS | see [the compiler](compiler.md) | see there, and the `lsp` fuzz target | partial (COMP-04) |
| Read files outside the workspace | Info disclosure | document store keyed by opened URIs; project load confined to the manifest dir (`LspServer.Projects.cs`) | `VelaWorkspaceTests` | covered |
| Oversized / malformed LSP message | DoS/Tampering | 64 MiB frame, 8 KiB header, JSON depth 64, oversize skipped, dup Content-Length → last (`LspMessageReader.cs`, `LspServer.cs:697`) | `OversizedContentLengthIsSkippedAndServerKeepsServing`, `HugeContentLengthIsNotBufferedAndDoesNotCrash`, `OversizedHeadersAreRejected`, `DuplicateContentLengthUsesTheLastValue` | covered |
| Malformed JSON/UTF-8/params crash the server | DoS | parse/invalid-request errors, session continues (`LspMessageReader.cs`, `LspServer.cs`) | `InvalidJsonReturnsParseErrorAndSessionContinues`, `InvalidUtf8ReturnsParseError`, `UnknownMethodReturnsMethodNotFound` | covered |
| Too many open documents | DoS | no limit: the editor decides which ones to open | none | accepted |
| A program without the token exhausts the memory of the adapter | DoS | the first line has a limit of 4,096 characters and 10 seconds (`DapServer.cs:26,834-858`) | `ALongFirstLineEndsTheConnection` | covered (COMP-07) |
| A program without the token keeps the real one out | DoS | several connections are read at the same time, and the port closes when the program connects (`DapServer.cs:763-812`) | `ConnectionsWithoutTheTokenDoNotDelayTheDebuggee` | covered (COMP-07) |
| Unauthorized process drives the debug session | Spoofing | 32-byte random token, constant-time compare (`DapServer.cs` `IsValidHello`); debuggee proves token (`VelaDebugger.cs`) | `IsValidHelloRequiresTheSessionToken` | covered |
| A connection that ends early, resets or sends something else ends the wait | DoS | its failure is only its own (`DapServer.cs:763-858`); the program goes on without the debugger after a protocol error (`VelaDebugger.cs`) | `ConnectionsThatResetDoNotDelayTheDebuggee`, `AConnectionThatEndsEarlyDoesNotEndTheOthers` | covered |
| `evaluate` runs arbitrary code | Elevation | resolves only literals & snapshot paths, never code (`DapServer.cs`) | `ParseVariablesAndEvaluateResolveSnapshotPaths` | covered |
| Oversized DAP body / header | DoS | 16 MiB body, 8 KiB header (`DapServer.cs`) | `OversizedFrameIsRejectedBeforeReadingTheBody` | covered |
| Debug port reachable off-host | Info disclosure | listener bound to `IPAddress.Loopback`, ephemeral port (`DapServer.cs`) | — | covered |
| An argument that is not valid ends the adapter | DoS | an answer with an error, and the session goes on (`DapServer.cs`). The editor is trusted, so the path can be any file | `AnArgumentThatIsNotValidIsAnAnswerAndNotTheEnd`, the `dap` fuzz target | covered (FZ-03) |

## Accepted limits
- The editor/IDE driving DAP `launch`/`setBreakpoints` is trusted; `launch` starts `vela run <program>` with the client's `program`/`cwd`/`velaPath`, so a malicious launch configuration is out of scope. Without `velaPath`, the adapter uses the `vela` beside it or the one of `PATH`, never one of the current folder (test `ACompilerWithoutAFolderComesFromThePath`).
- A message that is not an object, or whose `seq` or `command` has another type, ends the adapter with code 1 and a line in the error output.
- `vela-dap` spawning the debuggee executes its build, as with `vela run` (SECURITY.md).
- Cancellation (`$/cancelRequest`) and an open-document cap are absent, and the server answers one request at a time, so a slow document delays the others.
