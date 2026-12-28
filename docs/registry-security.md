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
| `Registry__MaxUploadsPerClient` | 2 | Of those, how many one account and one address may have |
| `Registry__MinUploadBytesPerSecond` | 8,192 | A slower request is closed, after 5 seconds of grace |
| `Registry__UploadTimeoutSeconds` | 600 | How long one upload may take. Give your proxy a little more |
| `Registry__MaxVersionsPerDay` | 200 | Versions that one account may publish in a day |
| `Registry__MaxNewPackagesPerDay` | 50 | New names that one account may publish in a day |
| `Registry__MaxBytesPerDay` | 256 MiB | Size of what one account may publish in a day |
| `Registry__MaxAccountBytes` | 1 GiB | Size of everything that one account published |
| `Registry__MaxTotalBytes` | 20 GiB | Size of all the packages. Choose less than half of your disk if the backups are on it |
| `Registry__MaxSignedListBytes` | 16 MiB | Size of the signed list, up to 30 MiB. Clients refuse a list above 32 MiB |
| `Registry__ReadRequestsPerMinute` | 1,200 | Reads for each address or user |
| `Registry__WriteRequestsPerMinute` | 60 | Writes for each address or user |
| `Registry__AuthRequestsPerMinute` | 10 | Sign-in, registration and similar requests |
| `Registry__TargetsLifetimeDays` | 14 | Validity of a signature. The server renews it at half of this time |

Sizes are in bytes. List only your own proxy in `TrustedProxies`. Everyone in that
range can choose the address that the rate limits count.

### Limits of an account {#quotas}

The limits are checked in the transaction that publishes, so simultaneous uploads
cannot exceed them. Days start at 00:00 UTC. `vela-registry set-limits` shows the
limits of one account and gives it others.

The limits of an account do not stop someone who can create many accounts. When
registration is open, only `MaxTotalBytes` and `MaxSignedListBytes` protect the
disk and the clients from packages. An entry of the signed list takes 140 to 310 bytes, depending
on the length of the name, so 16 MiB hold at least 50,000 versions. When one of
these two is reached, nobody can publish until you raise it or remove something.
Imports ignore the limits of the account, but not these two.

An account can report each package to the administrators once, and a new report takes
the place of its previous one. The registry keeps 50 reports of each account and 5,000 in
total, for 180 days. They take at most 60 MB, which `MaxTotalBytes` does not count. With
5,000, a new report takes the place of the oldest one of the account that has the most, so
a few accounts cannot leave the others without a place, and nobody loses their only
report. An account that has about as many as that one gets `registry_full` instead, and the
log has a warning. An account without reports gets it only when thousands of accounts have
one each. Then close the registration and remove those accounts with
[`disable-account`](#removal), which also removes their reports. A registry that already
had more than 5,000 before the limit keeps them until they are 180 days old.

## Configure publication {#configure-publication}

Any account can publish a name that nobody uses, and becomes its owner. Only
owners can publish more versions, unlist them, mark them as deprecated or invite
other owners. An administrator can reserve a prefix, such as `acme`, for one
account. Then only that account can create names that start with `acme.`, and they
show as verified.

A new name cannot differ from another one only in its separators: with
`acme.http-client` published, nobody can create `acme-http-client` or
`acme_http.client`. For the same reason a reserved prefix also covers `acme-` and
`acme_`. The owner of a prefix can use any name below it, also when an older one is
similar. Packages that already exist do not change, and `import` accepts any name.
A name without the separators, such as `acmehttpclient`, is a different name.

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
409. Nobody can replace or delete a published version, not even its owner. Only
the operator of the server can [remove one](#removal).

| Status | Meaning |
| --- | --- |
| 201 | Published and signed |
| 400 | The archive or its manifest is not valid. `detail` explains why |
| 401 | The key or session is missing, unknown or expired |
| 403 | You do not own the package, the prefix is reserved or the key has no such scope. `storage_quota_exceeded`: the account has no space left |
| 408 | The upload took too long |
| 409 | The version exists, or the operator removed it. `name_too_similar`: the new name differs from another one only in its separators |
| 413 | The archive is too large |
| 429 | Too many requests, or all upload places are in use. `daily_quota_exceeded`: the account published enough today. `Retry-After` says when to try again |
| 507 | `registry_full`: the registry accepts no more packages |

## Accounts and secrets {#accounts}

- A password has 10 to 256 characters, with at least five different ones. The handle,
  the email address, the name of the registry and the words `vela`, `registry`,
  `package` and `packages` do not count towards them. The server also refuses about
  8,900 of the [most used passwords](https://github.com/danielmiessler/SecLists).
- Passwords use the ASP.NET Core password hasher. After ten wrong passwords in 15
  minutes, the name that was typed is blocked for the network that sent them, and
  after a hundred for every network. The owner of the account can therefore sign in
  from elsewhere while somebody guesses. The user name and the email address count
  separately, so the answers do not tell that they belong together.
- Ten wrong two-factor codes block the account for every network, because whoever
  sends them knows the password.
- Two-factor authentication uses time-based codes, with ten recovery codes that
  work once. A code cannot be used twice. The clock of the phone can be up to 30
  seconds wrong in each direction.
- A session ends 14 days after its last use, and 30 days after the sign-in at the
  latest. It is in a `Secure`, `HttpOnly` and `SameSite=Strict` cookie. A request
  that uses the cookie to change something must come from the site's own origin.
- A sign-in ends the session that the browser already had. An account can have 50
  sessions, and one more sign-in ends the oldest. The person can
  [see their sessions and end one](#sessions).
- API keys and sessions are random, and the database has only their hashes. The
  log never contains them.
- Creating an API key needs the password again when more than ten minutes passed
  since the sign-in. Changing the password closes the other sessions and deletes the
  API keys, unless the person keeps the keys. `reset-password` always deletes them.
- The password that a request needs again also gives the session a new token, so a copy
  of its cookie stops working.
- Starting two-factor authentication needs the password in the same case, and stopping
  it always needs the password and a code. Both close the other sessions.
- After any of these changes, the server refuses the sign-ins and requests that began
  before with the previous credentials. The session that made the change continues
  with a new token, so a copy of its cookie stops working.
- An invitation to own a package is withdrawn when the owner who sent it is removed.
  Owners can see and withdraw the pending ones.

### List and end sessions {#sessions}

These requests use the session cookie, like the rest of the account:

| Request | Result |
| --- | --- |
| `GET /api/v1/account/sessions` | The open sessions: `id`, `createdAt`, `expiresAt` and whether it is the `current` one |
| `POST /api/v1/account/sessions/ID/end` | Ends one. The body is `{"password": "..."}`, or `{}` in the ten minutes after the sign-in |

The list does not say from which address or browser each session came, because the
server does not store it. To end all the others, change the password.

### Your part {#account-risks}

Four points need your attention:

- Serve only the registry and its site under the name of `Registry__PublicUrl`. A page of
  another application on that name could use the session of whoever visits it.
- The keys that encrypt two-factor secrets are in the `protection` directory of
  the data, without encryption of their own. Protect the data directory and its
  backups as you would protect a password database.
- The registration form cannot send a confirmation email. When an address is
  already in use, the answer is neutral, but it is not the answer of a new
  account. Keep registration closed if that matters to you.
- Somebody who loses the phone and the recovery codes needs `reset-password` with
  `--disable-two-factor`. Before you run it, check who asks, with a call or in person and as
  carefully as when you gave them the account. A message from their email address is not
  enough, because whoever took the mailbox can send it.

## What the server stores {#stored-data}

These are all the data about people and all the secrets that the server stores, from the
most to the least sensitive:

| Level | Data | Where it is and who can read it |
| --- | --- | --- |
| Secret | Passwords, session tokens, API keys and recovery codes | Only their hashes are in the database |
| Secret | Secrets of two-factor authentication | In the database, encrypted with the keys of the `protection` directory |
| Secret | The keys of `protection`, and the targets key | In files that only the service needs to read. The targets key is not in the data directory or in the backups |
| Personal | Email addresses | In the database, without encryption. The API shows each one only to its own account |
| Personal | The addresses that clients connect from | Only in the [log](#security-log). You decide who reads it and for how long you keep it |
| Internal | Reports about packages, reserved prefixes, limits of the accounts and the history of `audit` | In the database. Administrators read the first two through the API, and the operator reads the others with a command |
| Internal | Names, scopes and dates of API keys, dates of sessions, and invitations | In the database. The API shows them to the account, and invitations also to the owners of the package |
| Public | Names of accounts and their profiles, packages, owners and download counts | Anyone can read them. A download is counted without the address |

No command deletes an account. `disable-account` closes it and keeps its name and its
email address, so that nobody else can take the name.

## Keys and algorithms {#cryptography}

| Key or value | Algorithm | What it is for | How long it lasts |
| --- | --- | --- | --- |
| Root key, never on the server | ECDSA P-256 with SHA-256 | Signs the document that says which keys are valid | The document lasts one year. `renew-trust` signs the next one with the same key, or replaces it with `--new-root-key` |
| Targets key | ECDSA P-256 with SHA-256 | Signs the list of packages | Until `renew-trust --new-targets-key` |
| Keys of `protection` | AES-256 in CBC mode with HMAC-SHA-256 | Encrypt the secrets of two-factor authentication | The server creates a new one every 90 days, and a sign-in with a code encrypts the secret of that account again. The old ones read the secrets of the other accounts, so do not delete them |
| Secret of two-factor authentication, 160 random bits | HMAC-SHA-1, the default of RFC 6238 and the only one that every authenticator app supports | Checks the six-digit codes | Until the person stops two-factor authentication |
| Password | PBKDF2 with HMAC-SHA-512, 210,000 iterations and a random salt | Checks the password | The next sign-in updates a hash with fewer iterations |
| Session token and API key, 256 random bits | SHA-256 | Finds the session or the key | 30 days at most for a session, one year at most for a key |
| Recovery code, 140 random bits | SHA-256 | Replaces one six-digit code | One use |
| Archive of a package | SHA-256 | Detects a file that changed | Always, because a version does not change |
| Certificate and key for the proxy, only if you [add them](/guides/run-registry#internal-https) | The ones of your certificate: ECDSA P-256 in the guide | Encrypt the connection between the proxy and the server | The date of the certificate: 365 days in the guide |

Each key is only for the purpose of its row. The three hashes of random values have no
salt, because nobody can try so many values. The certificate and the key of the public
address belong to your proxy, and the server does not have them.

The recovery codes of 10 characters are the exception: older versions created them with
50 random bits, and somebody with a copy of the database could find them. They still
work. To replace them, stop two-factor authentication and start it again.

## Headers of the answers {#headers}

Every answer to a valid HTTP request has these headers, so a browser that opens one directly loads, runs and
embeds nothing:

| Header | Value |
| --- | --- |
| `Content-Security-Policy` | `default-src 'none'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'` |
| `X-Content-Type-Options` | `nosniff` |
| `Referrer-Policy` | `no-referrer` |
| `Strict-Transport-Security` | `max-age=31536000`, over HTTPS only |

The last one tells browsers to use only HTTPS with this address for a year. Your proxy
must report the protocol in `X-Forwarded-Proto`, as [the guide](/guides/run-registry#server)
says. The pages of the gallery web site are not part of this server and need their own
headers.

## Security log {#security-log}

The server writes one entry to its log for each of these events. A line with the time in
UTC, the level and the category `Vela.Registry.Server.SecurityLog` goes before the line of
the event:

```text
signed-in account=ana key=- client=203.0.113.7 subject=-
version-published account=ana key=4f1c09d2a7b35e68 client=203.0.113.7 subject=acme.http 1.2.0
refused code=invalid_credentials account=ana key=- client=198.51.100.9 request=POST /api/v1/auth/login detail=The account or the password is not correct.
```

| Event | Recorded when |
| --- | --- |
| `account-registered`, `signed-in`, `signed-out`, `session-ended` | An account starts, or a session starts or ends. A sign-in also ends the session that the browser had |
| `password-changed`, `two-factor-enabled`, `two-factor-disabled` | The credentials change |
| `profile-changed` | The public name, text or web site of an account changes |
| `api-key-created`, `api-key-deleted` | An API key changes. The `subject` is its `id`, the one that the account sees |
| `version-published`, `version-listed`, `version-unlisted`, `version-deprecated`, `deprecation-removed` | A version changes |
| `owner-invited`, `owner-removed`, `invitation-accepted`, `invitation-declined` | The owners of a package change. Withdrawing an invitation is also `owner-removed` |
| `package-reported` | Somebody reports a package. The text is only in the database |
| `prefix-reserved`, `prefix-released` | An administrator changes a reserved prefix |
| `refused` | The server refuses a change. `code` is the one of the answer |

A `refused` line has the level `Warning` for a wrong password or code, an API key that is
not valid, a change without a session, an action without permission, and a limit. The
others, such as data that is not valid, have the level `Information`. Their `detail` is
`-` when something does not exist or a package is not valid, because what somebody typed
can be an email address. A body that the server cannot read also has `account=-`, because the server looks
for the session after it. An address, a method or a type of content that the server does
not have changes nothing and is not recorded.

`key` is the `id` of the API key that made the request, and `client` is the address
that the server sees, so set `TrustedProxies` if you have a proxy. Passwords, codes,
tokens, keys and email addresses are never in the log. A refused sign-in of an account
that does not exist has `account=-`, because some people type their password in the
field of the name.

Refused reads are not recorded, because they can be repeated many times: look for them in
the log of your proxy. Of the requests above the general limits, the log has ten for each
minute at most, and the next one says how many are missing. What is left can still grow
with many addresses, so limit the size of the log, as
[the example](/guides/run-registry#server) does. Then many refused requests push the
older events out: to keep them as evidence, send the log to another system.

`reset-password`, `create-admin` and the commands that remove packages or change limits
run outside the server. They are in the history that `audit` shows.

## Remove a malicious package {#removal}

Unlisting hides a version from new projects, but projects that locked it can still
download it. The operator removes it with these commands, also while the server
works:

| Command | Removes |
| --- | --- |
| `remove-version NAME VERSION` | One version |
| `remove-package NAME` | Every version, and blocks the name |
| `disable-account HANDLE` | Every version that the account published, its sessions, its API keys and its reports. The account cannot sign in |

Without `--yes` they only say what they would remove. `--reason TEXT` goes to the
history that `audit` shows. The files and the entries of the signed list disappear
together, and a removed version number is never accepted again. The exception is
`import` with exactly the same archive, which brings the version back: use it to
correct a mistake. A removed name also blocks the new ones that only have other
separators. If an account should have one of them, reserve a prefix for it.

Three things remain outside the reach of the server:

- A project that restored the version keeps its copy in the cache.
- Backups made before still contain the version. Run the command again after you
  restore one.
- `disable-account` leaves the packages where other people also published. If nobody
  else owns one, `import --owner` gives it an owner.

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

`vela.lock` records the SHA-256 of each archive. A restore refuses another archive
for a locked version even when the signature is valid, so a stolen server cannot
change what an existing project uses. A project that has not locked the version has
only the signature.

The root expires one year after `init-trust` or `renew-trust`. If you miss that
date, restores fail for everyone until you renew it.

## Verification {#verification}

`tests/Vela.Registry.Server.Tests` starts the real server on this computer. It
covers accounts, keys, ownership, limits, concurrent publications, expiry, key
rotation and restored backups. It also runs the complete path with the real
command: publish, trust, add, restore and run.
