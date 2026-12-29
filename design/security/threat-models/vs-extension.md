# Threat model: Visual Studio extension (requirements)

**Nothing is built.** The repository has no extension yet. Phase 7 of the plan adds it. This page lists what its threat model must
show, from section 8.2 of the plan (A02 Security Misconfiguration, A08 Software or Data Integrity Failures). All rows are **open**.

## What it will protect

- The computer of a person who only opens a folder or a solution that somebody else wrote.
- Visual Studio itself: the part with the project system runs inside its process.

## Who can attack and from where

| Entry point | Attacker | Trust boundary |
| --- | --- | --- |
| Opened folder, `.velaproj`, `vela.toml`, `.vs`, `launch.vs.json` | Author of the repository | Opening is not running |
| `PATH`, registry, settings | Another local user | Only values of the user or of an administrator |
| Messages of `vela-lsp` and `vela-dap` | Hostile source text | Limits of size, text and not markup |
| VSIX file and its updates | Fake publisher | Signature, attestation, Marketplace |

## Requirements

| No. | Requirement | STRIDE | Proof that the phase must give |
| --- | --- | --- | --- |
| 1 | Find `vela`, `vela-lsp`, `vela-dap` and `dotnet` in the settings of the user, the registry or `PATH`, as an absolute path. **Never in the project folder or the current directory** | E | A folder with planted `vela.exe`, `vela-lsp.exe` and `dotnet.exe` starts none of them |
| 2 | Ignore relative and empty entries of `PATH`. Start each process with an absolute path and a list of arguments, never through a shell | E, T | Test with a relative entry and with a file name such as `a & calc.vela` |
| 3 | A setting inside the opened folder cannot choose the toolchain, its arguments or its environment | E | Test with such a setting in the folder |
| 4 | Opening a folder or project runs no code of it, restores no package and sends nothing | E, I | Test with a package project and a loopback registry that counts requests |
| 5 | `.velaproj` imports its targets from the installed extension only. A design-time build does not call `vela build` | E | Test with planted targets in the project folder |
| 6 | Build, run, debug and test start only after an action of the user. The debugger starts only that program | E | Test for each command |
| 7 | A missing toolchain opens the install page. The extension downloads and installs nothing | T | Test without Vela |
| 8 | Limits for size and time of LSP and DAP messages, and a limit for restarts after a crash | D | Test with a huge message and a server that always fails |
| 9 | Text of servers and packages is shown as text, and links open only `https` | S | Test with markup and `file:` links |
| 10 | The part inside the process is as small as possible and does not parse project files on its own | E | Review |
| 11 | The VSIX is signed, or its page says that it is not. It has an attestation and an SBOM | S, R | Release workflow |

## Accepted limits

- Decide in phase 7: network paths, trust of a folder (the trust settings of Visual Studio) and updates outside the Marketplace.
