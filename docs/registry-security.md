# Securing the self-hosted registry

`vela-registry` is the server behind a package gallery. This page says what it
checks, what it stores and what remains your responsibility. To install it, read
[Run your own registry](/guides/run-registry).

## Two independent protections {#trust-model}

- **Accounts and API keys** decide who can publish a name.
- **Signatures** let a client detect files that were changed after publication,
  by a proxy, a mirror or someone with access to the storage.

The signing key is on the server, because the server signs each publication. A
person who controls the running server can therefore publish and sign. The
offline root key limits the damage: it replaces the stolen targets key, and
clients follow the rotation. The registry does not review packages. Trusting it
means trusting its accounts, so review what you install.

## Configuration {#configuration}

Settings are environment variables. The first three are required, and the server
refuses to start with a value that it does not understand.

| Variable | Default | Meaning |
| --- | --- | --- |
| `Registry__PublicUrl` | | The public `https` address. Every URL in the feed starts with it |
| `Registry__DataPath` | | Database, packages and public metadata. Only the service may write here |
| `Registry__KeysPath` | | The targets key and the signed roots. The service only reads them |
| `Registry__Name` | `Vela Packages` | The name that the site shows |
| `Registry__Registration` | `closed` | `open` lets anyone create an account |
| `Registry__TrustedProxies` | none | Addresses or CIDR ranges whose `X-Forwarded-*` headers are believed |
| `Registry__AllowedOrigins` | none | More origins that may use a session cookie, for development |
| `Registry__AllowInsecureHttp` | `false` | Accepts an `http` address that is not this computer. Only for an isolated network |
| `Registry__MaxPackageBytes` | 32 MiB | Size of an archive, up to 256 MiB |
| `Registry__MaxExpandedBytes` | 256 MiB | Size of its content |
| `Registry__MaxArchiveEntries` | 10,000 | Files in an archive |
| `Registry__MaxConcurrentUploads` | 4 | Uploads at the same time, up to 64 |
| `Registry__ReadRequestsPerMinute` | 1,200 | Reads for each address or user |
| `Registry__WriteRequestsPerMinute` | 60 | Writes for each address or user |
| `Registry__AuthRequestsPerMinute` | 10 | Sign-in, registration and similar requests |
| `Registry__TargetsLifetimeDays` | 14 | Validity of a signature. The server renews it at half of this time |

List only your own proxy in `TrustedProxies`. Everyone in that range can choose
the address that the rate limits count.

## Configure publication {#configure-publication}

Any account can publish a name that nobody uses, and becomes its owner. Only
owners can publish more versions, unlist them, mark them as deprecated or invite
other owners. An administrator can reserve a prefix, such as `acme`, for one
account. Then only that account can create names that start with `acme.`, and they
show as verified.

An API key has a name, an expiry date of at most one year, a pattern of package
names and one or more scopes:

| Scope | Allows |
| --- | --- |
| `push-new` | Publishing a name for the first time |
| `push-version` | Publishing versions of a package you own |
| `unlist` | Hiding and showing versions |

`vela package push` sends the key in the `X-Vela-ApiKey` header, and only to the
origin of the source you chose. It does not follow redirects. Keys need HTTPS,
except for a server on the same computer.

## Publish an immutable version {#publish-an-immutable-version}

The archive is written to a private directory while its size is counted, and it
is checked before anything is visible:

- It must be a ZIP file within the limits. The expanded size is measured while
  reading, not taken from the archive.
- Paths that leave the package, links, duplicated names and names that Windows
  reserves are refused.
- `vela.toml` and `vpkg.json` must agree, and every file must match its hash.
- The icon must be a real PNG image, and the readme is served as plain text.
- Dependencies must come from the same registry.

The version, its place in the search and the new signed list become visible in
one transaction. When two people publish the same version, one of them receives
409. Nobody can replace or delete a published version, not even its owner.

| Status | Meaning |
| --- | --- |
| 201 | Published and signed |
| 400 | The archive or its manifest is not valid. `detail` explains why |
| 401 | The key or session is missing, unknown or expired |
| 403 | You do not own the package, the prefix is reserved or the key has no such scope |
| 409 | The version exists |
| 413 | The archive is too large |
| 429 | Too many requests, or all upload places are in use |

## Accounts and secrets {#accounts}

- Passwords use the ASP.NET Core password hasher. After ten wrong passwords or
  codes in 15 minutes, the account does not accept sign-ins for the rest of
  them.
- Two-factor authentication uses time-based codes, with ten recovery codes that
  work once. A code cannot be used twice.
- Sessions last 14 days, in a `Secure`, `HttpOnly` and `SameSite=Strict` cookie.
  A request that uses the cookie to change something must come from the site's
  own origin.
- API keys and sessions are random, and the database has only their hashes. The
  log never contains them.

Three points need your attention:

- The keys that encrypt two-factor secrets are in the `protection` directory of
  the data, without encryption of their own. Protect the data directory and its
  backups as you would protect a password database.
- The registration form cannot send a confirmation email. When an address is
  already in use, the answer is neutral, but it is not the answer of a new
  account. Keep registration closed if that matters to you.
- No command deletes a malicious package. An administrator can unlist it, so new
  projects do not select it, but projects that locked it can still download it.

## Signed metadata {#signed-metadata}

The feed serves these files below `/v3/tuf`:

- `root.json`, the current root, and `1.root.json`, `2.root.json` and so on, which
  let a client verify a rotation step by step.
- `targets.json`, the signed list of every archive with its size and hash, and the
  unlisted versions.

The server signs `targets.json` again when it starts, at half of its lifetime and
with every publication, always with a higher version. Clients refuse an expired
list and one older than they have seen, so a copy that someone keeps serving
stops working.

The root expires one year after `init-trust` or `renew-trust`. If you miss that
date, restores fail for everyone until you renew it.

## Verification {#verification}

`tests/Vela.Registry.Server.Tests` starts the real server on this computer. It
covers accounts, keys, ownership, limits, concurrent publications, expiry, key
rotation and restored backups. It also runs the complete path with the real
command: publish, trust, add, restore and run.
