# Releasing and installing Vela

Read the current release number from the root `VERSION` file.

These GitHub Actions workflows take part in a release:

- `Continuous Integration` builds and tests Windows, Linux, and macOS for every
  pull request and push to the primary branches (including UI/HTTP/gRPC adapter
  tests and API examples).
- `Deploy docs` builds the VitePress site (`docs/`, `npm run docs:build`) and
  deploys it to GitHub Pages. Preview locally with `npm run docs:dev` inside
  `docs/`.
- `Package smoke tests` builds and exercises unsigned installers on every
  supported platform.
- `Release compiler` produces Native AOT compiler binaries and installation
  artifacts when a version tag such as `v0.6.0` is pushed. The tag must match
  the `VERSION` file and name a commit of `master`. Manual `workflow_dispatch`
  can omit the version input to read `VERSION`.
- `Security gates` looks for secrets in the files and in the history, checks the
  rules of the workflows, and fails for a deprecated or vulnerable package.
- `CodeQL` analyzes C#, JavaScript and the workflows. `CodeQL self-test` proves
  every week that the analysis finds a planted weakness in each one.
- `Fuzzing` runs for 5 minutes for each target in a pull request. When you start it
  by hand, each target gets 8 hours of work: four processes of 2 hours.

## Ship a new version

1. Update `VERSION` and `CHANGELOG.md`.
2. Land the changes on `master`. Check that `Security gates` is green there and
   that **Security > Code scanning** has no open alert: the `CodeQL` workflow is
   green also when it finds a weakness. Start `Fuzzing` by hand on `master`: it
   takes about 2 hours and must find nothing.
3. Create and push the annotated tag:

```powershell
pwsh -File .\eng\release\tag-version.ps1 -Push
```

4. Confirm the `Release compiler` workflow published GitHub Release assets
   with the core runtime and all eight adapters. Confirm that the installer
   build kept `.wxs` and `.wixobj` files out of the distribution.
   Both package workflows run `eng/release/verify-install.ps1`, which builds and
   runs a program with every core module outside the repository. Run it on a
   local build with `-InstallDirectory` before you tag.
5. Confirm the `Deploy docs` workflow redeployed the Pages portal.
6. Download the assets into an empty directory and verify them. The script checks
   the list of files, `SHA256SUMS`, where each file was built and its component
   list. The workflow did this before it published; this step proves that the
   published files are the same. Run it on Linux with GitHub CLI, from the tagged
   checkout. For a signed release write `SIGNED=true` before the command, so that
   a missing signature is an error too.

```bash
tag="v$(tr -d '[:space:]' < VERSION)"
sha="$(git rev-list -n 1 "$tag")"
repo="stescobedo92/VelaMiniCompiler"
out="$(mktemp -d)"
gh release download "$tag" --repo "$repo" --dir "$out"
eng/release/verify-release.sh "$out" "${tag#v}" "$sha"
```

A tag-triggered release always publishes the generated artifacts. It signs them
when every platform credential is available; otherwise the workflow emits an
explicit warning and publishes unsigned artifacts with checksums and GitHub
provenance attestations. A manual run with `sign=true` still fails closed if any
required credential is missing.

## Local developer install

To install a PATH-visible `vela` from this repository without waiting for a
GitHub release:

```powershell
pwsh -File .\eng\install-local.ps1
```

```bash
./eng/install-local.sh
```

On Windows the script publishes Native AOT output under
`%LOCALAPPDATA%\Vela\bin` and appends that folder to the **user** `PATH`.
On macOS/Linux it publishes under `~/.local/lib/vela` and symlinks
`~/.local/bin/vela`. Open a new terminal afterwards, then run `vela --help`.

## Release artifacts

| Platform | Architectures | Artifacts | Global command |
| --- | --- | --- | --- |
| Windows | x64 | standalone `.exe`, portable `.zip`, `.msi`, graphical `-setup.exe`; signed when credentials are configured | machine `PATH` points to `C:\Program Files\Vela` |
| macOS | Apple Silicon, Intel | standalone executable, portable `.tar.gz`, `.pkg`, `.dmg`; signed and notarized when credentials are configured | `/usr/local/bin/vela` symlink |
| Linux | x64 | standalone executable, portable `.tar.gz`, `.deb`, `.rpm`; GPG signatures when credentials are configured | `/usr/local/bin/vela` symlink |

The Windows setup executable is a WiX Burn graphical wizard. It installs the
MSI per-machine, requests elevation, supports repair/uninstall, and updates the
machine `PATH`. The MSI remains suitable for enterprise deployment tools.

The macOS installer stores `vela`, `vela-lsp` and `vela-dap` in
`/usr/local/lib/vela` and creates a link to each one in `/usr/local/bin`. DEB and RPM
packages use that same layout. Installers and portable archives include `runtime/` plus `global.json`; this support project is
what lets an installed compiler lower and publish programs outside the Vela
repository. The bare standalone binary is supplied for inspection. It has no
`runtime/`, so it cannot build programs, not even inside the repository. The
portable archive is the complete relocatable distribution.

Every platform job creates two GitHub attestations for each of its files: where
it was built, and its components. The components are also in
`vela-<version>-<platform>.cdx.json`, a CycloneDX 1.6 file that
`eng/release/sbom.mjs` writes. It lists each installed file with its SHA-256, the
NuGet packages inside the programs, and the packages that `vela build` can
download later. Before the release starts, the workflow compares that list with
the content of the archive and of one installer of each platform, and verifies the
attestations of all files. Release assets always include `SHA256SUMS`; when
signing is enabled, Linux also publishes detached signatures and
`vela-linux-signing-key.asc`.

## Configure signing

Create a protected GitHub Environment named `release`. Restrict it to protected
version tags and require a reviewer before production releases. Store these
environment secrets there:

| Platform | Required secrets |
| --- | --- |
| Windows | `WINDOWS_CERTIFICATE_PFX_BASE64`, `WINDOWS_CERTIFICATE_PASSWORD` |
| macOS | `MACOS_APPLICATION_CERTIFICATE_P12_BASE64`, `MACOS_APPLICATION_CERTIFICATE_PASSWORD`, `MACOS_INSTALLER_CERTIFICATE_P12_BASE64`, `MACOS_INSTALLER_CERTIFICATE_PASSWORD`, `MACOS_APPLICATION_IDENTITY`, `MACOS_INSTALLER_IDENTITY`, `APPLE_NOTARY_KEY_ID`, `APPLE_NOTARY_ISSUER_ID`, `APPLE_NOTARY_KEY_P8_BASE64` |
| Linux | `LINUX_GPG_PRIVATE_KEY`, `LINUX_GPG_KEY_ID`, optionally `LINUX_GPG_PASSPHRASE` |

Use an organization-owned code-signing certificate for Windows. Base64 encode
the PFX before saving it. On macOS, use separate Developer ID Application and
Developer ID Installer certificates; base64 encode both P12 files and set the
identity values to the names reported by `security find-identity`. Base64 encode
the Notary API private key too.

The Linux private key must be ASCII-armored and `LINUX_GPG_KEY_ID` should be the
full fingerprint. It stays only in the protected environment; the workflow
exports its public key to the release. Signing secrets are never available to
pull-request workflows. They reach the steps that import a certificate, sign or
notarize, and also `Validate signing credentials`, which receives all of them except
the passphrase in every run, signed or not.

Before any platform publish starts, `Validate signing credentials` reports the
exact missing secret names. A tag-triggered run continues unsigned when secrets
are incomplete and adds a warning to the GitHub Release. A manual run requesting
`sign=true` fails closed instead. `LINUX_GPG_PASSPHRASE` remains optional; every
other secret in the table is required for signed artifacts.

## Create a release

Create and push an annotated semantic-version tag:

```powershell
git checkout master
git pull --ff-only
git tag -a v0.2.0 -m "Vela v0.2.0"
git push origin v0.2.0
```

The tag runs packaging, provenance attestation, checksum generation, and GitHub
release creation. Signing and notarization are also performed when all required
credentials are configured. Tags must use exactly `vX.Y.Z`, because MSI versions
require numeric three-part versions.

For a quick unsigned packaging validation, run **Package smoke tests**; it builds
the installers, runs programs from the extracted layout, then installs the MSI,
PKG and DEB and debugs a program with `vela-dap` from the `PATH`. For a versioned dry
run, use **Actions → Release compiler → Run workflow**, set `sign=false` and `publish=false`. For a recovery release, use
`sign=true` and `publish=true`, and select the tag of the version under **Use
workflow from**: a branch cannot publish.

## Install Vela

### Windows

Use `vela-<version>-win-x64-setup.exe` for the normal graphical wizard or the
MSI for managed deployment.

```powershell
.\vela-0.2.0-win-x64-setup.exe
# Close and reopen the terminal after installation.
vela --help
```

For unattended installation:

```powershell
msiexec /i .\vela-0.2.0-win-x64.msi /qn /norestart
```

The installer adds `C:\Program Files\Vela` to the machine `PATH` and installs
runtime support under `C:\Program Files\Vela\runtime`. Uninstall via **Installed
apps**.

### macOS

Download `macos-arm64` for Apple Silicon or `macos-x64` for Intel. Open the DMG
and run its PKG, or install directly:

```bash
sudo installer -pkg vela-0.2.0-macos-arm64.pkg -target /
vela --help
```

The installer creates the global links `vela`, `vela-lsp` and `vela-dap` in
`/usr/local/bin`. Uninstall with:

```bash
sudo rm -f /usr/local/bin/vela /usr/local/bin/vela-lsp /usr/local/bin/vela-dap
sudo rm -rf /usr/local/lib/vela
```

### Debian and Ubuntu

```bash
sudo apt install ./vela_0.2.0_amd64.deb
vela --help
```

### Fedora, RHEL, and compatible systems

```bash
sudo dnf install ./vela-0.2.0-1.x86_64.rpm
vela --help
```

Both Linux packages install a global `vela` command. Remove it with
`sudo apt remove vela` or `sudo dnf remove vela`.

## Verify a download

Check hashes:

```bash
sha256sum --check SHA256SUMS
```

Every release can be verified with `SHA256SUMS` and GitHub provenance
attestations. When the release page identifies the artifacts as signed, verify
the platform signatures as well. For Windows Authenticode:

```powershell
(Get-AuthenticodeSignature .\vela-0.2.0-win-x64-setup.exe).Status
```

The expected status for a signed artifact is `Valid`. For signed macOS
artifacts:

```bash
pkgutil --check-signature vela-0.2.0-macos-arm64.pkg
spctl --assess --type install --verbose=4 vela-0.2.0-macos-arm64.pkg
```

For a signed Linux release:

```bash
gpg --import vela-linux-signing-key.asc
gpg --verify vela_0.2.0_amd64.deb.asc vela_0.2.0_amd64.deb
```

Verify where a file was built, regardless of signing mode. Until 0.14 only the
standalone executables have this attestation; from the next version, every file
except `SHA256SUMS` has it:

```bash
gh attestation verify ./vela_0.15.0_amd64.deb --repo stescobedo92/VelaMiniCompiler \
  --source-ref refs/tags/v0.15.0
```

To check an installed compiler against the list of its files, run this from a
checkout of the repository. It names each file that was added or changed:

```bash
node eng/release/sbom.mjs check vela-0.15.0-linux-x64.cdx.json /usr/local/lib/vela
```

GitHub artifact attestations require a public repository on Free, Pro, or Team,
or GitHub Enterprise Cloud for private/internal repositories. See GitHub's
[artifact attestation documentation](https://docs.github.com/en/actions/how-tos/secure-your-work/use-artifact-attestations/use-artifact-attestations)
for availability and verification details.
