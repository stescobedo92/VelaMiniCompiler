# Threat model: CI and release

Scope: `.github/workflows/**`, `.github/dependabot.yml`, `eng/packages/core-packages.mjs`, `eng/release/**` and `eng/tests/**` as far as CI runs
them. [How each gate works](../../../docs/releasing.md) is in the documentation.

## What it protects

- The files of a release: they must come from the tagged commit and from the declared tools.
- The signing certificates (none is set today), the attestation identity and the tokens of the workflows.
- `master`, the tags and the documentation site, which publishes the fingerprint of the public registry.

## Who can attack and from where

| Entry point | Attacker | Trust boundary |
| --- | --- | --- |
| Pull request | Anybody with a fork | `pull_request` with a read-only token and no secrets |
| Push of a branch or a tag `v*`, `workflow_dispatch` | Stolen token or app with write access | Rules of the repository, environment `release` |
| Actions | Author of an action, stolen tag | Commit hash |
| Tools: WiX, Playwright, gitleaks, SharpFuzz, npm packages | Author or registry of the tool | Fixed version, checksum |
| NuGet packages of the build and of the example programs | Author of the package | nuget.org, search for vulnerable and deprecated packages |
| Files of a release after publication | Stolen token with write access | Immutable releases, attestations |

## Threats and controls

`workflows.mjs` is `eng/tests/workflows.mjs`, which reads every workflow in each pull request. Its tests plant each defect.

| Threat | STRIDE | Control | Test | State |
| --- | --- | --- | --- | --- |
| Code of a fork reads a secret or writes to the repository | I, E | Only `pull_request`, `contents: read` by default, no secrets outside the environment `release` | `workflows.test.mjs` | covered |
| Text of an event becomes a shell command | T, E | No expression with text of an event in a command. Inputs and the tag name pass through `env` and a pattern | `workflows.test.mjs`, CodeQL for workflows | covered |
| Changed action | T | A commit hash for every action. Dependabot updates them | `workflows.test.mjs` | covered (SUP-12) |
| Changed build tool | T, E | A fixed version for every tool, or a checksum in the line after its download. `dpkg-deb` and `rpmbuild` of the distribution make the Linux packages. npm installs without scripts, both the documentation and the browsers that `ci.yml` uses | `workflows.test.mjs` | covered (SUP-11) |
| A step reads a secret that it does not need | I | Each secret is in the `env` of the step that uses it, and only in jobs with the environment `release` | `workflows.test.mjs` | covered (SUP-11) |
| Packages of other authors run in the release | T, I | The job `verify` has no environment, no secrets and a read-only token | `workflows.test.mjs` | covered |
| Poisoned cache or changed artifact | T | `release.yml` uses no cache. `publish` checks the attestation of each file before it publishes, and only the build jobs can attest | `verify-release.test.mjs`, `workflows.test.mjs` | covered |
| Release from a wrong commit | T, S | The tag must equal `VERSION`, and its commit must be on `master`. Nothing checks that CI passed for it | `workflows.test.mjs` | partial (SUP-13) |
| Release without the owner | E | Rules for `master` and `v*`, and a reviewer in the environment `release`, set by the owner. This project cannot read the last one | none | partial (SUP-13) |
| File changed after the build | T, R | Provenance attestation of every file but `SHA256SUMS`, which names all of them | `verify-release.test.mjs` | covered |
| Release changed after publication | T | Immutable releases are on | none | covered (SUP-13) |
| Unsigned files look official | S | Manual runs refuse to publish without signatures. A tag publishes, and the notes say that the files are not signed | none | partial |
| Unknown content of a release | R | A list of components for each platform in CycloneDX, compared with the files of an archive, and attested | `sbom.test.mjs`, job `verify` | covered |
| Known vulnerable or deprecated packages | T | NuGet and npm, in each change and each week. An exception has a last day | `dependencies.test.mjs` | covered |
| A secret in a commit | I | Every version of every file and every commit message is read, in each change and each week. GitHub also refuses known tokens at the push | `secrets.test.mjs` | covered |
| Changed documentation site | T, S | Only `master` deploys. The job that runs npm has no deployment token | `workflows.test.mjs` | covered (SUP-12) |
| Weak code goes unnoticed | T | CodeQL for C#, JavaScript and workflows, and fuzzing of seven readers of external data | `codeql-self-test.yml` and `eng/tests/fuzz.sh self-test` plant defects | covered |

## Accepted limits

- **The files are not signed** with a certificate of Windows, Apple or a Linux distribution. An attestation proves which workflow built a file. It
  does not prove that the tools of that workflow were honest.
- The runners of GitHub, GitHub itself, nuget.org and the Go checksum database are trusted. The builds are not reproducible bit by bit.
- NuGet has no lock files in the repository. Direct packages have an exact version, and the first restore of a new version trusts nuget.org.
- The steps of the job `publish` before the check of the attestations are not compared word for word. A change in them needs a review.
- The gates `Secrets in files and history`, `Workflows and dependencies` and the fuzzing are not required by the rules of `master` yet.
- One person owns the repository, so a second reviewer is not possible for each change. The rules for tags and branches still stop mistakes and
  stolen tokens.
