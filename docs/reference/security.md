---
title: Security model
description: Authenticated publishing, signed restores, credential storage, and the HTTP/SQL/debug safety defaults.
---

# Security model

This page summarizes the security defaults that ship in the toolchain. The
full audit trail lives in the repository report
(`security_best_practices_report.md`), including the remediation record for
findings SEC-01 through SEC-12.

## Registries and packages

- **Authenticated, immutable publishing.** The [self-hosted registry](/registry-security)
  accepts a package only from its owners, with an API key limited by scope, name
  pattern and expiry, or from a signed-in session. Published versions cannot be
  overwritten (409), uploads are capped at 32 MiB while streaming, and the
  archive must unpack safely and match its own list of hashes.
- **Signed restores.** HTTP(S) registries must serve TUF metadata; the signed
  targets choose the version and bound the download. Trust is anchored only
  through an explicit root (`vela package trust --fingerprint`,
  `--trusted-root` or `VELA_TUF_ROOT`) or a root
  already pinned per source; trust on first use requires the
  `VELA_TRUST_ON_FIRST_USE=1` opt-in and is never anchored over plain HTTP
  (loopback aside) unless `VELA_ALLOW_INSECURE_TOFU=1`. Unsigned registries
  require `--allow-unsigned` (or `VELA_ALLOW_UNSIGNED=1`). Cached copies
  record their provenance and builds refuse copies not verified against the
  declared source.
- **Credentials.** Gallery API keys are DPAPI-encrypted for the current user
  on Windows (legacy plaintext is re-encrypted on the next write) and stored
  owner-only on Unix. Pushes require HTTPS outside loopback, and a service
  index cannot move the publish endpoint to cleartext or to another origin.
  There is no built-in registry that could receive a key by mistake.

## Tools of the compiler {#tools}

- **Programs.** `vela` starts `dotnet`, Clang and the linker of a kernel by
  their full path. It looks for them in the absolute folders of `PATH`, for the
  linker also beside Clang and, on Windows, for Clang also where LLVM and Visual
  Studio install it. The debug adapter looks for `vela` beside itself and then in
  `PATH`. `VELA_CLANG`, `VELA_LLD`, `VELA_PATH` and `velaPath` accept a path, or a
  name to look for.
- **Runtime.** A build compiles the runtime projects that are installed with the
  compiler. The folder of your program does not change which ones.
- **Links.** `vela doc` and `vela portable` do not write through a symbolic link
  that is inside the working folder, because a project can include one. They stop
  and name it. They follow the links of other folders.
- **Messages.** The control characters and the marks of direction in a source, a
  manifest or an answer of a registry are visible characters in the messages of
  `vela`, such as `␛`. The output of your program is not changed.

## Runtime adapters

- **SQL:** prefer `execute_params`/`query_params`; values bind through the
  driver and never become SQL text.
- **HTTP client:** only headers that cannot be secret follow a redirect to
  another origin or from HTTPS to HTTP; `http.add_header` rejects line breaks;
  buffered bodies cap at 32 MiB; streamed reads are individually time-bounded.
- **HTTP server:** [filters](/guides/rest#filters) run before every answer except
  health checks; handler errors return a generic `internal_error` and the reason
  goes to the log; bodies over the limit answer 413; TLS starts at 1.2, also in gRPC. Every
  answer has `X-Content-Type-Options: nosniff`, and none names the server.
- **Processes:** `system.exec` starts the program that `system.which` finds in
  `PATH`, never one of the current folder, and uses no shell. Windows runs `.cmd`
  and `.bat` files with `cmd.exe`, so their arguments cannot have quotation
  marks, percent signs or line breaks. The time limit includes the output, even
  if a process in the background keeps it open.
- **Collections:** the hash of a key depends on a secret of each process, so a
  client cannot choose keys that make a map or a set slow. This includes numbers,
  dates, text, tuples, records, structs, enums and optional values, also behind an
  interface or `Any`. `FrozenMap` and `FrozenSet` do not promise it: use them only with
  keys that you trust. All the values of `Secret`, and all the `CryptoKey` of one size,
  have the same hash, which says nothing about them, so do not use many as keys.
- **Debugger:** DAP frames cap at 16 MiB and the loopback debug channel
  requires a per-session token with a time-bounded handshake. The adapter closes
  the port when the program connects.

## Functions for your program {#functions}

- **Passwords:** `crypto.hash_password` uses PBKDF2 with HMAC-SHA-256 and 600 000
  iterations. The stored text names the algorithm and its cost. Argon2id is not
  included.
- **Encryption:** `crypto.encrypt` uses AES-256-GCM and chooses the nonce. The
  context ties a value to its place. A program cannot select a mode or a nonce,
  and the [format](/guides/secrets-and-encryption#format) will not change.
- **Secrets:** a `Secret` and a `CryptoKey` write `***` in the output, in logs and
  in JSON. The message of a failure never contains a password, a key or a secret.
  The memory of the program is not erased.
- **Signatures:** `crypto.verify_hmac_sha256` compares in constant time.
- **Files:** `io.child` rejects a name that leaves its folder, and temporary files
  are private to the current user on Linux and macOS.

See [Secrets and encryption](/guides/secrets-and-encryption) for the limits of each one.

## Supply chain

Restore and build fail on known-vulnerable NuGet packages
(`NuGetAuditMode=all`, NU190x as errors). CI runs the full test matrix, CodeQL
for C#, JavaScript and the workflows, fuzzing of the code that reads files and
messages of other people, a search for secrets, and a check for vulnerable and
deprecated packages. Dependabot updates NuGet, npm and GitHub Actions. You can
[check where a download was built and what it contains](/release/installers#verify). The SDK is pinned by `global.json` (`latestFeature` within the
pinned major), so a new major SDK never arrives silently.

A package with a known vulnerability is updated or removed before anything else, whatever its
severity: until then, the checks of every change fail. A package that its authors abandoned can
stay only with a reviewed exception, which has a last day. The other updates are reviewed every
week.

A build does not run the MSBuild files, the analyzers or the source generators of
the packages in the `[nuget]` section of your program, nor those of their
dependencies. The code of a package runs when your program calls it. Even so, build
only programs that you trust.

In a build, NuGet reads the settings of your user and of the computer, and the
`NuGet.Config` files from your user folder up to the root of the drive. It does not
read any other, such as one beside the compiler or your program. To use a private
feed, add it to the
[`NuGet.Config` of your user](https://learn.microsoft.com/nuget/consume-packages/configuring-nuget-behavior).
A build does not install, update or repair the workloads of the SDK. Use
`dotnet workload` for that.
