---
title: Packages
description: Source libraries, the standard CLI/logging packages, and signed registries.
---

# Packages

[Restore a source library from a local registry](../examples/project-tools#packages).

Vela applications can `include` source-linked packages declared in `vela.toml`.

```toml
[package]
name = "my-app"
version = "0.1.0"
kind = "application"

[dependencies]
vela.std.cli = { path = "../../../packages/vela.std.cli" }
```

Shipped std packages:

- `vela.std.cli` — typed commands and options
- `vela.std.log` — leveled logging
- `vela.std.config` — env/JSON config helpers
- `vela.std.http` — bounded plaintext HTTP/1.1 **client** over TCP
- `vela.std.test` — comparisons and generated values for tests

Hosted REST/GraphQL/gRPC use **core modules** (`vela.core.http`, …), not the
plaintext client package.

### Install the standard packages {#install-standard}

::: info Since Vela 0.8.0
`vela package trust` and `vela package source` are not in version 0.7.0.
:::

The [package gallery](https://stescobedo92.github.io/vela-packages-io/) has the standard packages. Trust its key and make it your registry once on each computer. Then add packages in the folder of your project.

```sh
vela package trust --source https://stescobedo92.github.io/vela-packages-io/registry/v3/index.json --fingerprint fc783e36239cc84abfdf8faacfa6bd086a0c2d2ac8fe51e99afe4553651da71c
vela package source https://stescobedo92.github.io/vela-packages-io/registry/v3/index.json
vela package add vela.std.cli@^0.1.0
```

The gallery also has a page and a package for each `vela.core` module, with its functions and an example. The compiler contains those modules, so a program uses them without installing anything. A package can never replace one.

The gallery is read-only for now. New packages arrive by pull request.

## Registry dependencies

A dependency can also come from a registry: a server, a static feed or a file
directory.

```toml
[dependencies]
acme.math = { version = "^1.0.0", source = "https://packages.example/v3/index.json" }
```

[Publish and consume packages](/guides/publish-packages) goes through the whole
process, and [Run your own registry](/guides/run-registry) explains how to host
one. `NAME = "^1.0.0"`, without a source, uses
[your default registry](/guides/publish-packages#source).

Manage those declarations without editing the manifest by hand:

```powershell
vela package search math --source https://packages.example/v3/index.json
vela package add acme.math@^1.0.0 --source https://packages.example/v3/index.json
vela package restore
vela package outdated
vela package update
vela package update acme.math --version ^2.0.0
vela package remove acme.math
```

`add` and `restore` download packages with their dependencies into the local
cache (`~/.vela/cache`, or `VELA_CACHE_DIR`) and write `vela.lock`. Builds only
read that cache. They use the locked versions and refuse copies that were not
verified against the declared registry, whose archive is not the one that
`vela.lock` records, or whose files are not the ones of that archive. `restore`
repairs those copies. When the cache has everything in `vela.lock`, it needs no
network, as long as you trust the same root of the registry as when they were
verified. Otherwise it downloads up to eight packages at the same time. It sends
a request again up to two times after a connection that fails or ends in the
middle of the answer, HTTP 429 or HTTP 5xx. `vela check` and `vela vet` never
write the lock, and no command writes it through a link. The results of `search`
never decide what is trusted: the signed list does.

Functions exported by a source package are prefixed with the package's last
name segment: package `acme.math` declares `fn math_answer(...)` and consumers
call it as `math.answer(...)` through their include alias.

## Signed registries

Package restores verify TUF (The Update Framework) metadata that a registry
publishes under `tuf/` (`root.json` and `targets.json`), and trust is explicit
by default. Name the fingerprint of the registry's root once, and it is pinned
for that source in `~/.vela/trust` (`VELA_TRUST_DIR` moves that directory):

```powershell
vela package trust --source https://packages.example/v3/index.json --fingerprint 3f1c...e09a
```

A root file works as well: pass `--trusted-root` to `add`, `restore` or `update`,
or set `VELA_TUF_ROOT` for every source. The fingerprint or the file must come from an independently authenticated channel, not
from the registry itself. Once pinned, key rotation and cached archives keep
being verified, and rollback or corrupt packages are rejected. Trust on first
use is an explicit opt-in (`VELA_TRUST_ON_FIRST_USE=1`); it is never
established over plain HTTP (loopback aside) unless
`VELA_ALLOW_INSECURE_TOFU=1` accepts that risk explicitly. Registries without
TUF metadata require the explicit unsigned opt-in (`--allow-unsigned` or
`VELA_ALLOW_UNSIGNED=1`), which cannot downgrade a source that already has
trust established; copies restored that way record their unsigned provenance
and are only consumed again under the same opt-in. The signed protocol
implements the root and targets roles; it does not claim full TUF snapshot,
timestamp, or delegation support. See the [CLI reference](/reference/cli) for
the restore options and [registry security](/registry-security) for the server.

- **Version selection.** On a signed HTTP registry the version comes from the
  verified targets metadata: the highest `<name>/<version>/package.vlpkg` target
  that satisfies the requested range. The unsigned `packages/<name>/index.json`
  is read only for registries explicitly allowed to be unsigned, so a registry
  cannot steer a restore to an older version that is still signed. Prereleases
  need a range that names one, and an unlisted version needs its exact number.
- **Root rotation** follows TUF §5.3. `tuf/root.json` is always the latest root,
  and every rotation is also published as `tuf/<version>.root.json`. A client
  that trusts version N fetches N+1, N+2, … up to the latest version, and each
  step must be signed by a threshold of the previous root's keys and of its own
  keys. The walk stops at the first missing version and is capped at 64 steps;
  intermediate roots may have expired, but the final root may not, and the
  client pins it. A registry that publishes only `root.json` can still rotate
  one step at a time, because its new root must be signed by the root clients
  already trust.

The repository's `examples/registry-dogfood` builds a small signed registry for
local testing.
