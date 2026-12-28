# Decision 0004: Security gates use few tools, and each one must find a planted defect

Date: 2026-12-28. Status: accepted for Phase 2.

## Context

Master prompt 8.3 asks for automatic gates: secrets, CodeQL for each language,
an SBOM and provenance for each release file, dependencies, and fuzzing. A gate
that never fails proves nothing, and each new tool runs with access to the source
or to the release.

## Choice

| Gate | Tool | Proof that it works |
| --- | --- | --- |
| Secrets in files and history | `eng/tests/secrets.mjs` with gitleaks 8.30.1, built by Go from its verified source | `secrets.test.mjs`: new secrets in lock files, images, UTF-16 text, long files, old commits, merges, messages and names. Each scan also needs to find a planted token |
| Rules of the workflows | `eng/tests/workflows.mjs`, no dependency | A planted defect for each rule in `workflows.test.mjs` |
| CodeQL for C#, JavaScript and workflows | `codeql.yml` | `codeql-self-test.yml`: one weakness for each language, every week |
| Vulnerable and deprecated packages | NuGet audit, `npm audit`, `eng/tests/dependencies.mjs` | Tests with planted reports |
| Components of a release | `eng/release/sbom.mjs`, CycloneDX 1.6 | Tests with a changed, an extra and a missing file |
| Origin of a release | `actions/attest`, and `eng/release/verify-release.sh` before publication | Tests with an extra, a missing, a changed and a swapped file, a missing attestation and a moved tag |
| Fuzzing | SharpFuzz 2.3.0 and libFuzzer | `fuzz.sh self-test`: a crash, a hang, too much memory and a stack overflow, each found and repeated |

The owner approved gitleaks and SharpFuzz on 2026-12-28. Both have the MIT
licence, run only in tests and are not part of Vela or its installers.

Alternatives:

- **An SBOM tool (Syft, CycloneDX for .NET).** They read the project or the folder,
  but not both. None lists the packages inside a Native AOT program together with
  the SHA-256 of each installed file, which is what `check` compares.
- **zizmor and actionlint** instead of our own rules. They are good tools, and both
  give no result above "low" for these workflows. As a gate they add two more
  programs, and they do not know the rules of this release, such as the order of
  the attestations.
- **fpm** for DEB and RPM. It came without a version, as root, in the job that signs.
  `dpkg-deb` and `rpmbuild` make the same packages with tools of the distribution.
- **A corpus that CI keeps between runs.** It would find more, but a pull request
  could change it. The long run before a release starts from the same seeds.

In a release the signing secrets reach only the steps that import a certificate, sign
or notarize, and the job `signing_preflight`, which checks that they exist and receives
all of them except the passphrase of the Linux key in every run, signed or not. Only the
jobs that build can attest. The job that runs the published programs can change an
artifact of the run, so the publication verifies the list of files, their names and
each attestation again.

gitleaks does not read the repository itself, because then it skips lock files,
images and binary files, obeys a `.gitleaksignore` file, misses a secret that lies
in two of the parts in which it reads a long file, and reports success when git
fails. `secrets.mjs` gives it every version of every file, and every commit, in short
files that overlap. A file has its real name only for the rules that need it.

## Consequences

- No gate looks for vulnerable or deprecated GitHub Actions, or for the .NET tools
  in `.config/dotnet-tools.json`. The actions have the hash of a commit, and
  Dependabot updates them and warns about known vulnerabilities. The tools have an
  exact version and need a look by hand.
- A pull request starts all the checks with every push, so a new push ends the run of
  the previous one. On `master` every commit keeps its complete run, and a merged or
  closed pull request does not end its own. The groups belong to the repository, so a pull
  request that changes a workflow can end another run. Somebody can start that run again,
  and a setting of the repository decides who needs an approval to run workflows.
- A pull request that touches the compiler, the package client, the language server
  or the debug adapter takes about 15 more minutes of CI for fuzzing. It runs in
  parallel with the tests.
- The rules of the workflows know the common tools that download others. They help the
  person who reviews a change and do not stop somebody who hides a download.
- Fuzzing of 5 minutes finds shallow defects only. The long run gives each target 8
  hours of work, as four processes of 2 hours, and is a manual step of a release.
- `xunit` 2 is deprecated without a known vulnerability. The exception ends on
  2027-06-30 and then the gate fails.
- The logs of CI are public. A serious defect that fuzzing finds in a pull request
  is visible before its fix.

## What would reverse it

A second maintainer or a private mirror would allow private results of long fuzzing
runs. If the rules in `workflows.mjs` grow beyond this repository's needs, use
zizmor instead.
