---
title: Packages
description: Source libraries, the standard CLI/logging packages, and signed registries.
---

# Packages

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

Hosted REST/GraphQL/gRPC use **core modules** (`vela.core.http`, …), not the
plaintext client package.

## Registry dependencies

A dependency can also come from a `.vlpkg` source-library registry (a file
directory or the self-hosted registry server) instead of a local path:

```toml
[dependencies]
acme.math = { version = "^1.0.0", source = "https://registry.example/" }
```

Manage those declarations without editing the manifest by hand:

```powershell
vela package search math --source https://registry.example/
vela package add acme.math@^1.0.0 . --source https://registry.example/
vela package outdated .
vela package update .
vela package update acme.math --version ^2.0.0
vela package remove acme.math .
```

`add` restores the package into the local cache (`~/.vela/cache`, or
`VELA_CACHE_DIR`) and rewrites `vela.lock`; builds resolve registry
dependencies from that cache and refuse copies that were not verified against
the declared HTTP(S) source. Discovery (`search`) never influences which
version a restore trusts: signed targets metadata still chooses it.

Functions exported by a source package are prefixed with the package's last
name segment: package `acme.math` declares `fn math_answer(...)` and consumers
call it as `math.answer(...)` through their include alias.

## Signed registries

Package restores verify TUF (The Update Framework) metadata that a registry
publishes under `tuf/` (`root.json` and `targets.json`). The first successful
restore from a registry pins its root in `~/.vela/trust`; `VELA_TRUST_DIR`
moves that directory and `VELA_TUF_ROOT` pins an explicit `root.json` for every
source. First trust is never established over plain HTTP (loopback aside)
unless `VELA_ALLOW_INSECURE_TOFU=1` accepts that risk explicitly. HTTP(S)
registries without TUF metadata are rejected unless
`VELA_ALLOW_UNSIGNED=1` is set and no root is pinned for them; copies restored
that way record their unsigned provenance and are only consumed again under
the same opt-in.

- **Version selection.** On a signed HTTP registry the version comes from the
  verified targets metadata: the highest `<name>/<version>/package.vlpkg` target
  that satisfies the requested range. The unsigned `packages/<name>/index.json`
  is read only for registries explicitly allowed to be unsigned, so a registry
  cannot steer a restore to an older version that is still signed.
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
