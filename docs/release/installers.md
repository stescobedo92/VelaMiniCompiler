---
title: Installers & signing
description: Release artifacts, PATH layout, and signing environment.
---

# Installers & signing

Pushing a version tag such as `v0.3.0` runs **Release compiler**. Manual
`workflow_dispatch` can build without publishing.

## Layout

Installers and portable archives include:

- `vela` / `vela.exe`
- `vela-lsp` / `vela-lsp.exe` — the language server for editors
- `vela-dap` / `vela-dap.exe` — the [debug adapter](/guides/debugging)
- `runtime/` — core runtime project
- `ui-runtime/`, `http-runtime/`, `grpc-runtime/` — adapters
- `global.json` — SDK pin

## Verify a download {#verify}

Each release has a `SHA256SUMS` file, and each of its other files has a signed
record of the workflow and the commit that built it. The records of installers
and archives start with the version after 0.14; until then only the standalone
executables have one. To check a file, install the
[GitHub CLI](https://cli.github.com) and run:

```bash
gh attestation verify vela-0.15.0-win-x64-setup.exe --repo stescobedo92/VelaMiniCompiler \
  --source-ref refs/tags/v0.15.0
```

The command fails if the file was changed, or if this repository did not build it
from the tag of that version. It does not replace the signature of the platform:
Windows and macOS still warn about a release without one.

`vela-<version>-<platform>.cdx.json` lists the components of each platform in
CycloneDX format, with the SHA-256 of each installed file and the packages inside
the programs. Tools that look for known vulnerabilities can read it.

## Signing

Protected GitHub Environment `release` holds platform secrets. Tag releases
publish even when signing credentials are incomplete (with a warning and
SHA256SUMS + attestations). Manual `publish=true` still requires `sign=true`
and starts from the tag of the version.

Full secret table and install commands live in the repository
`docs/releasing.md` archive companion.
