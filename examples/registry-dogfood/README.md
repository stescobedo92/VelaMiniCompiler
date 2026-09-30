# Registry dogfood

This example shows how to publish a tiny library package into a local file registry with signed TUF metadata.

## Package layout

- `package/` — source package with `vela.toml` and `src/lib.vela`
- `registry-data/` — populated by the pack script

## Pack a file registry

From the repository root:

```powershell
./examples/registry-dogfood/pack-registry.ps1
```

The script:

1. packs `package/` into `registry-data/dogfood.lib/0.1.0/package.vlpkg`
2. writes signed `registry-data/tuf/root.json` and `registry-data/tuf/targets.json`
3. uses an ephemeral ECDSA P-256 test key (development only)

## Restore

```powershell
dotnet test tests/Vela.Packages.Tests/Vela.Packages.Tests.csproj --filter TufRestore
```

Or from the CLI:

```text
vela package restore dogfood.lib --version ^0.1.0 --source file:///absolute/path/to/examples/registry-dogfood/registry-data
```

## HTTP registry

Start the registry server with the dogfood data root:

```powershell
$env:RegistryRoot = (Resolve-Path examples/registry-dogfood/registry-data)
dotnet run --project src/Vela.Registry.Server
```

TUF metadata is served from `/tuf/root.json` and `/tuf/targets.json`, and each
published root version from `/tuf/{version}.root.json` (see
[Root rotation](#root-rotation)).

## Trust pinning

The first successful restore from a registry pins its TUF root in
`~/.vela/trust/<sha256-of-source>.json`; later restores from that source require
TUF metadata signed by the pinned keys (or a root rotation signed by them), and
HTTP(S) registries without TUF metadata are rejected. Because `pack-registry.ps1`
signs with a new ephemeral key on every run, restoring again after re-packing
fails on the pin. For this development registry, either:

- set `VELA_TRUST_DIR` to a throwaway directory for the session, or
- delete the trust file named in the restore error before restoring again.

`VELA_TUF_ROOT=/path/to/root.json` pins an explicit root for every source, and
`VELA_ALLOW_UNSIGNED=1` allows an HTTP(S) registry without TUF metadata only
while no root is pinned for it.

## Root rotation

Root rotation follows TUF §5.3. `tuf/root.json` always holds the latest root,
and every rotation is also published as `tuf/<version>.root.json` (for example
`tuf/2.root.json`, `tuf/3.root.json`). A client whose pinned root is version N
then:

1. fetches versions N+1, N+2, … up to the version of `tuf/root.json`, stopping
   at the first version the registry does not publish (HTTP 404/403 or a missing
   file);
2. accepts each step only when a threshold of the previous root's keys and of
   the new root's own keys signed it, and the file holds exactly the next version;
3. caps the walk at 64 steps;
4. allows expired intermediate roots, but rejects an expired final root;
5. pins the final root.

A registry that publishes only `root.json` still rotates one step at a time: the
new root must be signed by the root clients already pinned. Re-running
`pack-registry.ps1` generates a new key rather than a rotation, so the
trust-pinning workaround above still applies.
