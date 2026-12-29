# Threat model: installers

Scope: `eng/release/**` and `eng/install-local.*`. MSI and setup wizard (WiX 3.14.1), PKG and DMG, DEB and RPM.
Reviewed with the public files of v0.14.0. The changes of the release workflow apply from the next version.

## What it protects

- The programs that an administrator installs for all users of a computer: `vela`, `vela-lsp`, `vela-dap` and the runtime projects.
  The compiler builds these projects from source, so a changed `.csproj` runs code for each user who builds a program.
- The search path of the computer and the rights that the installer has while it runs.
- The certainty that a downloaded file comes from this project.

## Who can attack and from where

| Entry point | Attacker | Trust boundary |
| --- | --- | --- |
| Download of an installer | Network attacker, fake site, stolen release rights | HTTPS and the GitHub release |
| Installation with administrator rights | Local user without these rights | Windows Installer, `installer`, `dpkg`, `rpm` |
| Installed folder and `PATH` | Local user without administrator rights | Permissions of the system folders |
| Build of the packages | Compromised build tool (WiX, `dpkg-deb`, `rpmbuild`, `pkgbuild`) | Release workflow, see [CI and release](ci-release.md) |
| `install-local.*` | Content of the cloned repository | The developer who runs it |

## Threats and controls

| Threat | STRIDE | Control | Test | State |
| --- | --- | --- | --- | --- |
| Normal user changes installed programs (Windows) | T, E | `vela.wxs:11, 18-19`: per machine, in Program Files, inherited permissions | `package-smoke.yml`, "Install the MSI and debug a program from the PATH", installs but does not read permissions | partial |
| Normal user changes installed programs (Linux) | T, E | `linux/build-packages.sh:37-48, 75, 99`: `root:root`, 0755 and 0644. Checked in v0.14.0 | `package-smoke.yml`, "Install the DEB and debug a program from the PATH", does not read permissions | partial |
| Normal user changes installed programs (macOS) | T, E | `macos/build-package.sh:37-48`: 0755 and 0644, and `pkgbuild` gives the files to `root`, which is its default. Homebrew on Intel can own `/usr/local` | none for permissions | partial |
| Planting through `PATH` | E | `vela.wxs:22-28`: the entry is last and names a folder of administrators | none | partial |
| Custom action with input of a user | E | There is no custom action, service or registry key | none | partial |
| Folder chosen in a silent installation | E | `INSTALLFOLDER` is not in `SecureCustomProperties`. An administrator who chooses a folder that all can write loses the protection | none | partial |
| Script of a package that runs as `root` | E | DEB and RPM have none. PKG: three links with fixed relative targets (`macos/build-package.sh:49-55`) | `package-smoke.yml`, "Install the PKG and debug a program from the PATH" | covered |
| DLL or link attack during the setup | E | WiX 3.14.1 has the fixes for CVE-2024-24810, CVE-2024-29187 and CVE-2024-29188 | none | partial |
| Changed installer after the build | T, S | A provenance attestation for every file, and `SHA256SUMS`. The job that publishes stops without them | `eng/release/verify-release.test.mjs` | covered |
| Fake publisher | S | No platform signature. The release notes say so, and `gh attestation verify` proves the origin | none | partial |
| Unknown content | R | A `.cdx.json` file for each platform lists every installed file with its SHA-256, and the packages inside | `eng/release/sbom.test.mjs`, job `verify` of `release.yml` | covered |
| Missing runtime files | D | `verify-install.ps1` builds a program with all core modules from the installed files | `verify-install.ps1`, `verify-debugger.ps1` | covered |
| Build tool replaced | T | WiX has a fixed version and is inside a NuGet package. The Linux packages use the tools of the distribution (SUP-11) | `eng/tests/workflows.test.mjs` | covered |
| Local development installation | T | `install-local.*` write only to folders of the user, without `sudo` | none | partial |

## Accepted limits

- Installers are **not signed**. Windows SmartScreen and macOS Gatekeeper warn. [The check with `gh attestation verify`](../../../docs/release/installers.md)
  proves which workflow and commit built a file. Signatures need certificates of the owner.
- The setup wizard is signed in one step in `release.yml`. WiX v3 needs a separate signature for its engine. Do this with the first certificate.
- WiX v3 has no community support since February 2025. A new problem in its engine needs a change to another tool or a paid version.
- An administrator can install the files anywhere and change them.
- The tests install the packages and use them, but do not read the permissions of the installed files.
- The compiler uses the .NET SDK and the C++ linker that it finds on the computer. The installer does not install or check them.
