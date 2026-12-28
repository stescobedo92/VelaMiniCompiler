# Decision 0002: Local runs use an isolated, process-local environment

Date: 2026-12-26. Status: accepted by delegation from the owner.

## Context

Phase 0 (see `artifacts/phase0-report.md`) found on this machine:

- `C:\Users\stesc\Projects` carries a Low mandatory integrity label and an
  `Everyone` deny entry, inherited by the repository.
- `dotnet` on PATH is a broken dotver shim pointing at a deleted temp file;
  the machine-wide muxer has no usable .NET 10 SDK. The repo-local SDK at
  `.dotnet\dotnet.exe` is 10.0.405 and satisfies `global.json`.
- Dotnet processes launched from agent shells cannot create temp directories
  under `%LOCALAPPDATA%\Temp` nor refresh the NuGet audit cache under the
  profile (NU1900). With `TEMP`, the NuGet caches and `DOTNET_CLI_HOME` under
  the git-ignored `artifacts\` folder, restore and build pass with 0 warnings.
- The shell token has no symbolic-link privilege and PFX import into user key
  storage is denied, so 13 of 3,970 tests fail locally with those errors
  (plus one junction-path case, `ALinkCannotTakeANameOutside`, tracked as a
  diagnostic). CI passed the same areas on `windows-2025` for 0.13.0.

## Choice

Every local dotnet, test and benchmark run in Phase 1 uses, for that process
only:

- `.\.dotnet` first on PATH (Vela itself spawns plain `dotnet`),
- `TEMP`/`TMP`, `NUGET_HTTP_CACHE_PATH`, `NUGET_PACKAGES`,
  `NUGET_PLUGINS_CACHE_PATH` and `DOTNET_CLI_HOME` under `artifacts\`,
- `VELA_HOME` and `VELA_CACHE_DIR` under `artifacts\` (rule 2.4).

The local green bar until the branch reaches CI is: build with 0 warnings and
the test suite failing only with the 13 known environment failures above and
no new ones. No ACL, integrity label, PATH or other system setting is changed
without the owner's yes for that exact change. Benchmark timing runs use the
project affinity `--cores 5555` on this i9-12900K and nothing else runs while
`vela-perf` measures.

## Consequences

- Measurements are reproducible on this machine without touching system state.
- Symbol-link and TLS-storage behaviour cannot be verified locally; CI (or the
  owner's own terminal) remains the authority for those tests.
- The 13-failure list is a regression tripwire: any additional failure is a
  real signal until proven otherwise.

## What would reverse it

The owner repairs the machine state (Projects label and deny entry, the dotver
shim, a machine-wide .NET 10 SDK, the symlink privilege), or the branch is
pushed and CI becomes the routine gate. Either way the same commands must
pass without the isolated caches before this decision is retired.
