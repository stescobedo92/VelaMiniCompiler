---
title: Publish and consume packages
description: Describe a library, publish it to a registry, and use it from another project with verified restores.
---

# Publish and consume packages

A registry is a web site and a feed: people browse it, and `vela package`
publishes to it and restores from it. This guide publishes a small library and
then uses it from an application. Both are complete projects of the repository,
in `examples/packages/receipt-text` and `examples/packages/shop-receipt`.

The commands use `https://packages.example/v3/index.json`. Replace it with the
address that your registry shows, or [run your own](/guides/run-registry).

## 1. Describe the library {#describe}

::: code-group

<<< @/../examples/packages/receipt-text/vela.toml [vela.toml]

<<< @/../examples/packages/receipt-text/src/lib.vela [src/lib.vela]

<<< @/../examples/packages/receipt-text/tests/receipt.vela [tests/receipt.vela]

:::

The functions start with the last part of the package name: `examples.receipt`
declares `receipt_price`, and its users call `receipt.price`.

Only `name`, `version` and `kind` are required. The rest is what the package page
shows:

| Key | Content |
| --- | --- |
| `title`, `summary`, `description` | The name to show, one line for search results, and a longer text |
| `authors`, `tags`, `targets` | Lists separated by commas |
| `license` | An SPDX identifier, such as `MIT` |
| `project_url`, `repository_url` | `https` links |
| `readme` | A Markdown file; `README.md` is used when it exists |
| `icon` | A PNG file of 128 KiB or less |
| `release_notes` | What changed in this version |

Names use lower-case letters, digits, dots, hyphens and underscores. `pack`
converts a name with capitals to lower case, because registries compare names
ignoring case.

## 2. Choose your registry {#source}

Vela has no built-in registry. Name one in each command with `--source`, or
choose your default once:

```sh
vela package source https://packages.example/v3/index.json
```

`vela package source` prints the current default and `vela package source none`
removes it. The `VELA_REGISTRY_SOURCE` variable takes precedence over it, which
is useful in CI. The commands below assume a default.

## 3. Publish {#publish}

Create an account on the registry's web site, then an API key on your account
page. Give the key only the scopes it needs, a name pattern such as
`examples.*`, and an expiry date. The site shows it once. If you signed in more
than ten minutes ago, it asks for your password again.

```sh
vela test examples/packages/receipt-text
vela package pack examples/packages/receipt-text
vela package login
vela package push examples/packages/receipt-text/artifacts/examples.receipt.1.0.0.vpkg
```

`pack` checks the archive with the rules of the registry, so a missing icon or a
wrong license is reported before the upload. `login` asks for the key without
showing it, or reads it from standard input. In CI, set `VELA_API_KEY` instead of
running `login`. Do not write a key in a command: other users of the computer can
read the arguments of a program, and the shell keeps them in its history.

The first push of a name makes you its owner. You can invite other owners on the
package page, where you also see the invitations that nobody has answered and can
withdraw them. A registry can refuse a new name that looks like one of another
owner, or that starts with a [reserved prefix](/registry-security); the error
gives its reason. A version never changes once it is published: to correct a mistake,
publish a new version and unlist or deprecate the wrong one.

A registry limits how much one account publishes in a day and keeps in total. The
error says which limit you reached and when it starts again. The operator can give
your account other [limits](/registry-security#quotas).

If your password leaks, change it on your account page. This also deletes your API
keys, unless you clear the checkbox.

::: tip Dependencies of a library
A published package can only depend on packages of the same registry. Replace
`path` dependencies with published versions before packing; `pack` names the
ones that are left. A restore refuses a published package that uses a local path
or names another registry.
:::

`pack` does not follow links. It stops when the license, the readme, the icon, a
source or the `artifacts` folder is one, because a link can publish a private file
of your computer.

## 4. Trust the registry {#trust}

Every restore checks signatures. Vela must know which root key signs the
registry, and it asks you once per registry. Without a fingerprint, the command
shows the one the registry serves and trusts nothing:

```sh
vela package trust
vela package trust --fingerprint 3f1c...e09a
```

Compare the fingerprint with one you received through another channel, such as
the operator's documentation or a colleague. Someone who can replace the
registry's files can also replace a fingerprint shown beside them. After this
step a changed root is refused, unless it is a rotation signed by the key that
you trust.

## 5. Use the package {#consume}

::: code-group

<<< @/../examples/packages/shop-receipt/vela.toml [vela.toml]

<<< @/../examples/packages/shop-receipt/src/main.vela [src/main.vela]

:::

In the repository, the application uses the library beside it. Change it to the
published version and run it:

```sh
vela package search receipt
vela package remove examples.receipt examples/packages/shop-receipt
vela package add examples.receipt@^1.0.0 examples/packages/shop-receipt
vela run examples/packages/shop-receipt
```

```text
Coffee .............2.50
Vela book .........19.05
Total .............21.55
```

`add` downloads the package and its dependencies, checks their signatures,
writes the dependency with its registry in `vela.toml`, and records the exact
versions in `vela.lock`. If something fails, both files stay as they were.

## 6. Restore and update {#restore}

Commit `vela.toml` and `vela.lock`. On another computer, or in CI:

```sh
vela package restore
vela build
```

`restore` installs the versions in `vela.lock`, also when newer ones exist or
when the author has unlisted one of them. Building never downloads anything: it
uses the restored copies.

`vela.lock` also has the SHA-256 of each archive, and only that archive is used. A
published version never changes, so `restore` stops when it needs a locked version
and the registry has another archive for it, even with a valid signature. A computer
that has the right archive in its cache does not ask the registry, so it goes on.
Ask the owner of the package or the operator of the registry what happened. To
accept the new archive, delete the entry of that package from `vela.lock` and run
`vela package restore`.

A lock written by an earlier version of Vela has no hashes. It stays valid, and the
next `restore` or `build` adds them. Commit the file again.

```sh
vela package outdated
vela package update
vela package update examples.receipt --version ^2.0.0
```

`update` moves dependencies to the newest version that their range allows. A
range such as `^1.0.0` never selects a prerelease. Name one explicitly, as in
`examples.receipt@2.0.0-rc.1`, or use a range that contains one, such as
`^2.0.0-rc.1`.

An application uses one version of each package. When two packages accept
different ranges, `restore` chooses the newest version that both accept. For
example, `^1.0.0` and `~1.2.0` give the newest 1.2, and the command says which
package decides it:

```text
Note acme.core is at v1.2.4, because 'acme.beta' needs ~1.2.0
```

A prerelease is chosen only when every range accepts it. A version that its author
unlisted is chosen only when one of the packages names exactly that version, or
when `vela.lock` already has it. With `--offline`, which cannot ask the registry,
a version of the cache counts as listed. When there is no version for all, the error
names two packages that exclude each other. Vela does not go back to an older
version of one of them by itself: write the range that you want in `vela.toml`.
The order of the dependencies there and the speed of the network do not change
the result.

The name of a package can exist in two registries with other code. A dependency
of a published package comes from the registry of that package, and two packages
that want the same name from two registries are an error. Only the application
chooses: declare that package in its `vela.toml`, with the `source` that you
trust. `update` shows every package whose registry changes.

## In CI {#ci}

```sh
export VELA_REGISTRY_SOURCE=https://packages.example/v3/index.json
vela package trust --fingerprint "$REGISTRY_FINGERPRINT"
vela package restore --locked
vela build --locked
```

`--locked` fails instead of changing `vela.lock`: when the file is missing, when it
does not match `vela.toml`, when it has a version that a range does not accept, and
when an archive has no hash. Without the option,
`restore` corrects the file, and in CI nobody would see that it was not committed.

`VELA_HOME` moves the cache, the trust records, the default registry and the
stored credentials to another directory. Cache its `cache` directory to avoid
downloading packages again: `restore` checks what is there against `vela.lock`, and
asks the registry only for what is missing.
