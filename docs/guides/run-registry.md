---
title: Run your own registry
description: Create the signing keys, start the server or export a static feed, and keep it backed up and signed.
---

# Run your own registry

There are two ways to host packages:

- **The server** (`vela-registry`) has accounts, API keys, search, downloads and
  publishing. It is one process with one data directory.
- **A static feed** is a folder of files for any web host, such as GitHub Pages.
  It is read-only: you add packages by exporting it again.

Clients use both in the same way and check the same signatures. The
[registry security](/registry-security) page explains what the server
guarantees and what it leaves to you.

## 1. Create the keys {#keys}

Do this on your own computer, not on the server:

```sh
dotnet run --project src/Vela.Registry.Server -- init-trust --out trust
```

| Directory | Content | Where it belongs |
| --- | --- | --- |
| `trust/offline` | The root key | On your computer or an encrypted drive, with a backup. Never on the server |
| `trust/keys` | The targets key and `1.root.json` | On the server, in its keys directory |

The command prints the fingerprint of the root. Publish it where your users can
check it without asking the registry, for example in your project's
documentation.

The server signs every publication with the targets key. If that key is stolen,
the root key replaces it, and clients accept the change. If the root key is lost
or stolen, every client has to trust a new root by hand. To start the server with that
one, run `init-trust` with another folder, leave only the new files in the keys directory
of the server and delete the folder `tuf` of its data directory. Then make the next
[backup](#backup) in an empty folder.

## 2. Try it on your computer {#local}

```sh
export Registry__PublicUrl=http://localhost:5080
export Registry__DataPath=$PWD/registry-data
export Registry__KeysPath=$PWD/trust/keys
export Registry__Registration=open
export ASPNETCORE_URLS=http://localhost:5080
dotnet run --project src/Vela.Registry.Server
```

`http://localhost:5080/v3/index.json` is the address for `--source`. Plain HTTP
is accepted only for this computer.

The server provides the API, and the gallery web site is a separate application
that uses it. Without the web site, an account and a key come from two requests:

```sh
base=http://localhost:5080
request() { curl -sS -b jar -c jar -H "Origin: $base" -H "X-Vela-Request: 1" -H "Content-Type: application/json" "$base/api/v1/$1" -d "$2"; }
request auth/register '{"handle":"ana","email":"ana@example.com","password":"a long password"}'
request account/api-keys '{"name":"laptop","scopes":["push-new","push-version"],"pattern":"*","expiresInDays":30}'
```

The second answer contains the key in `secret`. The file `jar` holds the
session: delete it afterwards.

## 3. Run it on a server {#server}

Build the image from the root of the repository:

```sh
docker build -f src/Vela.Registry.Server/Dockerfile -t vela-registry .
```

The container listens on port 8080 as user 1654, without a shell. Copy
`trust/keys` to the server, and let that user read it:

```sh
sudo chown -R 1654:1654 keys && sudo chmod -R u=rX,go= keys
docker network create --subnet 172.30.0.0/24 --ip-range 172.30.0.128/25 registry
docker run -d --name registry --network registry --restart unless-stopped \
  --read-only --cap-drop ALL --security-opt no-new-privileges \
  --log-opt max-size=50m --log-opt max-file=5 \
  -v registry-data:/data -v "$PWD/keys:/keys:ro" \
  -e Registry__PublicUrl=https://packages.example \
  -e Registry__TrustedProxies=172.30.0.0/24 \
  vela-registry
```

Put a reverse proxy with HTTPS in the same network, and do not publish port 8080:
the server believes the address and the protocol that `TrustedProxies` report.
The proxy must send `X-Forwarded-For` and `X-Forwarded-Proto`. With Caddy, this
is enough:

```text
packages.example {
    reverse_proxy registry:8080
}
```

The server sends its own [security headers](/registry-security#headers), so do not
add them again in the proxy.

An upload may take ten minutes. If you set a limit for the body in the proxy, such
as `read_body` in the `servers` options of Caddy, make it longer than that. Limit
the memory of the container too: 640 MB are enough for the default settings.

Create the first administrator. The command reads the password from its input,
so it does not stay in the shell history:

```sh
read -rs password && printf '%s\n' "$password" | docker exec -i registry /app/vela-registry create-admin ana ana@example.com
```

New accounts are closed by default. `Registry__Registration=open` lets anyone
register. The [settings](/registry-security#configuration) are environment
variables.

### Encrypt the connection of the proxy {#internal-https}

In the example only the containers of one Docker network can see the traffic between the
proxy and the server. If other computers or programs share that network, or the proxy is
on another computer, use HTTPS there too, because the passwords travel on it. Create a
certificate for the name `registry`:

```sh
mkdir tls
openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:P-256 -noenc -days 365 \
  -subj /CN=registry -addext subjectAltName=DNS:registry \
  -keyout tls/registry.key -out tls/registry.pem
cp tls/registry.pem registry.pem
sudo chown -R 1654:1654 tls && sudo chmod -R u=rX,go= tls
```

Add these options to `docker run`:

```sh
  -v "$PWD/tls:/tls:ro" \
  -e ASPNETCORE_HTTPS_PORTS=8443 \
  -e Kestrel__Certificates__Default__Path=/tls/registry.pem \
  -e Kestrel__Certificates__Default__KeyPath=/tls/registry.key \
```

Give Caddy the file `registry.pem`, so that it accepts only this server:

```text
packages.example {
    reverse_proxy https://registry:8443 {
        transport http {
            tls_trust_pool file /etc/caddy/registry.pem
        }
    }
}
```

Port 8080 keeps answering without encryption for `healthcheck`, so do not publish it.
Replace the certificate before the 365 days end and restart both.

Encryption does not say who connects. The server believes the address that a trusted
proxy reports, so `Registry__TrustedProxies` must have only the address of the proxy when
something else shares the network. Otherwise that something chooses an address for each
attempt, and the limits of wrong passwords do not stop it. In the network of the example,
start Caddy with `--ip 172.30.0.2` and use `Registry__TrustedProxies=172.30.0.2`. Docker
gives the other containers an address of `--ip-range`, so none of them gets that one. A
network without this option can give it to another container: [save the
log](#upgrade) of its containers, remove them and the network, and create them again.

If the proxy is on another computer:

1. Publish the port on the private address of this one: `-p 10.0.0.5:8443:8443`.
2. Put the address of the proxy in `Registry__TrustedProxies`. In Caddy, use
   `reverse_proxy https://10.0.0.5:8443` and add `tls_server_name registry` below
   `tls_trust_pool`.
3. Let only the proxy reach the port, with the firewall of your network or of your
   provider. `-p` chooses the address that listens, not who can connect, and the rules of
   `ufw` do not apply to the ports that Docker publishes. The rules for one computer go
   in the [`DOCKER-USER` chain](https://docs.docker.com/engine/network/firewall-iptables/).

## 4. Or export a static feed {#static}

Put the `.vpkg` files in a folder and export them:

```sh
vela-registry export-static --packages packages --out site/v3 \
  --public-url https://example.github.io/packages/v3/ --keys trust/keys
```

`--public-url` is the address of the folder that will contain `index.json`. It
can be below another path. The command checks each package like the server does,
and one invalid file stops it. It replaces a previous export completely, and
refuses any other folder that is not empty. It keeps the roots of the previous export and
refuses another root with the number of one of them, because clients would reject it. In an
empty folder it cannot compare them, so keep every `N.root.json` in `trust/keys`.

`add`, `restore` and `search` work against the result. `push` answers that the
registry is read-only.

The signature lasts 90 days, or what `--expires-days` says. Export again before
that, for example with a scheduled CI job. Such a job needs the targets key as a
secret, so create separate keys for the feed: a stolen CI secret must not be able
to sign for your server. Without `--keys` the feed is unsigned, and every user has
to accept that with `VELA_ALLOW_UNSIGNED=1`.

## 5. Look after it {#operations}

### Back up {#backup}

```sh
docker run --rm --volumes-from registry -v "$PWD/backup:/backup" vela-registry backup /backup
```

The copy is consistent while the server works, and the next one adds only new
files. User 1654 must be able to write in the target folder. Move the copy to
another machine. It contains password hashes and email addresses, and not the
signing keys: keep those separately.

To restore, stop the server, put the copy in an empty data directory and start it
again. The keys directory needs every `N.root.json` of `trust/keys`, because the copy can be
older than the last root. The server signs the restored state when it starts, and clients
accept it.

### Upgrade the server {#upgrade}

::: warning Back up before each upgrade
A new version can change the database when it starts. An older version then
refuses to open it, with the message `The registry database was written by a newer
version of vela-registry.` The backup is the only way back.
:::

1. Make a backup and check that the command ends without an error.
2. Stop the server and start the new version with the same data directory.
3. Run `healthcheck` and restore a package from a project.

To go back, stop the server and restore the backup with the old version. Everything
published after the backup is lost, so check the upgrade soon.

The image also has .NET and parts of Ubuntu, which get their own security updates. Build it
again every month, also when the registry has no new version. `--pull` brings the newest
base images:

```sh
docker build --pull -f src/Vela.Registry.Server/Dockerfile -t vela-registry .
```

The container that runs keeps the old image. Stop it, save its log and remove it. Docker
deletes the log with the container:

```sh
docker stop registry
docker logs registry > "registry-$(date +%F-%H%M%S).log" 2>&1 && docker rm registry
```

Then repeat the `docker run` command. The data is in the volume `registry-data`.

### Renew the root {#renew}

A root lasts one year. The server warns in its log 60 days before it expires.
On the computer that has the offline key:

```sh
vela-registry renew-trust --dir trust
```

Copy the files that the command names to the server and restart it. Clients follow
the rotation without doing anything, and the fingerprint you published before
still works, because the old key signs the new root. `--new-targets-key` also
replaces the targets key: use it when the server may have been compromised. No later root
can name the replaced targets key again. If the command stops before its end, run it again,
and then copy `targets.key.pem` too.

The folder `tuf` of the data directory has every root that the server has published. If
`trust/keys` does not have one of them, copy it from there, with the `targets.key.pem` of
the server, before you run the command. Clients reject another root with the same number,
and the server does not start with it.

`--new-root-key` replaces the root key, for example when other people will keep it. The
old key signs the new root for the last time and stays in `offline` as
`root.key.pem.old`. Add the new one to your backup, and delete the old one from there only
when the server has started with the new root. If somebody else has the old key, this is
not enough: that person can sign another root for the clients that have not seen yours.
Publish the new fingerprint and ask everyone to trust the registry again with it.

### Watch the log {#log}

`docker logs registry` shows the [security log](/registry-security#security-log): when and
from which address somebody signed in, published or changed an account, and what was
refused. Many `refused code=invalid_credentials` lines for one account mean that somebody
is guessing its password.

For a program that collects your logs, `Logging__Console__FormatterName=json` writes each
event as one line of JSON. The example keeps the last 250 MB. The lines contain names and
addresses of people, so decide who can read them and for how long you keep them.

If somebody has entered an account, `reset-password` ends their sessions, API keys and
requests in progress. `disable-account` closes the account and also removes what it
published.

### Other commands {#commands}

| Command | Use |
| --- | --- |
| `import DIR [--owner HANDLE]` | Publishes a folder of `.vpkg` and older `.vlpkg` files |
| `reset-password HANDLE [--disable-two-factor]` | Sets a password read from the input, closes the sessions and deletes the API keys |
| `set-limits HANDLE [--versions-per-day N] [--new-packages-per-day N] [--bytes-per-day N] [--total-bytes N] [--defaults]` | Shows the [limits of an account](/registry-security#quotas), or changes the ones you name |
| `remove-version NAME VERSION [--reason TEXT] [--yes]` | [Removes](/registry-security#removal) one version. Without `--yes` it only says what it would do |
| `remove-package NAME [--reason TEXT] [--yes]` | Removes a package and blocks its name |
| `disable-account HANDLE [--reason TEXT] [--yes]` | Closes an account and removes what it published |
| `audit` | Lists what these commands and `create-admin` changed, with their reasons. `import` is not in it |
| `healthcheck` | Exits with 0 when the server answers. The image uses it |

### Size and speed {#capacity}

With 5,000 packages and 10,000 versions, limited to 4 CPUs in a Linux container
and with 16 clients, the server answers about 2,100 text searches, 27,000 package
pages and 18,000 small downloads per second, with 143 MB of memory. A publication
takes about 30 ms. It signs the list of all versions, so it takes longer when the
registry grows, but other writes do not wait for that. The list is
1.4 MB, or 0.5 MB compressed, and each restore downloads it. `benchmarks/Vela.Registry.Benchmarks`
repeats the measurements of the reads on your machine.
