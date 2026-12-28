---
title: Protect an API
description: Decide who can call each route with roles, policies and tokens, and replace the signing keys without a restart.
---

# Protect an API

A server with JWT keys answers 401 to every request without a valid token. Then each route of a controller says who else can call it. You can also give tokens from your own login, and replace the keys while the server runs.

::: info Since Vela 0.8.0
`@policy`, `@anonymous` and the functions of this page need Vela 0.8.0 or later. Version 0.7.0 supports `http.use_jwt` with one fixed secret, and `@role`.
:::

## Run a complete API {#start}

The `examples/packages/invoices-api` package lets customers read their own invoices and accountants read all of them.

::: code-group

<<< @/../examples/packages/invoices-api/src/web/controller.vela [controller.vela]

<<< @/../examples/packages/invoices-api/src/main.vela [main.vela]

<<< @/../examples/packages/invoices-api/src/domain/invoices.vela [invoices.vela]

<<< @/../examples/packages/invoices-api/tests/access.vela [tests/access.vela]

:::

Run the tests, create a key and start the server from the package directory.

```sh
cd examples/packages/invoices-api
vela test .
vela run . --quiet -- rotate first
vela run .
```

In a second terminal, in the same directory, get a token for the customer `ada` and read two invoices.

::: code-group

```powershell [PowerShell]
$token = vela run . --quiet -- token ada
$headers = @{ Authorization = "Bearer $token" }
Invoke-WebRequest http://127.0.0.1:8084/invoices/1 -Headers $headers -SkipHttpErrorCheck
Invoke-WebRequest http://127.0.0.1:8084/invoices/2 -Headers $headers -SkipHttpErrorCheck
```

```sh [sh]
token=$(vela run . --quiet -- token ada)
curl -i -H "Authorization: Bearer $token" http://127.0.0.1:8084/invoices/1
curl -i -H "Authorization: Bearer $token" http://127.0.0.1:8084/invoices/2
```

:::

The first answer is 200 with the invoice. The second is 403, because that invoice is for another customer. With `token linus accountant` both are 200.

## Choose who can call a route {#access}

| Attributes of the method | Who gets an answer |
| --- | --- |
| None | Everyone with a valid token |
| `@role("accountant")` | Users with that role |
| `@policy(can_read)` | Users for whom `can_read` returns `true` |
| `@role("accountant") @policy(can_read, is_open)` | Users with the role, when every policy returns `true` |
| `@anonymous` | Everyone, also without a token |

A request without a valid token gets 401, and a user who is not allowed gets 403. The server does not start when a route has a role or a policy and no keys are configured.

These attributes belong to controllers. Routes added with `http.route` and Swagger need a valid token when the server has keys. `/health/live` and `/health/ready` answer without a token, because a load balancer has none. They only return a status.

## Write a policy {#policies}

A policy is a method of the same controller that receives the request and returns `Bool`. It can use the services of the controller, and it can be `async`. The compiler reports `VEL3026` when the name is not a method of that form or when the method is private.

| Expression | Value |
| --- | --- |
| `req.subject` | The user of the token |
| `http.has_role(req, "accountant")` | Whether the token has the role |
| `http.claim(req, "company")` | Other data of the token, or an empty text |
| `http.param(req, "id")` | The resource in the path |

Policies run after the [filters](../examples/http-pipeline#filters) and before the method. If a policy ends with an exception, the request gets 500 and the method does not run.

Give the same answer for a resource that does not exist and for one of another user, as `can_read` does. Otherwise a stranger can find out which ones exist.

## Give tokens {#tokens}

```vela
let roles = Vector<Text>();
roles.append("accountant");
let claims = HashMap<Text, Text>();
claims.set("company", "vela");
let token = http.issue_token(server, "ada", roles, 15, claims);
```

Call `http.issue_token` in an `@anonymous` route after you check the password of the user. The number is the duration in minutes, up to 30 days. The claims are optional.

- Everyone who has the token can read its claims. Do not put secrets in them.
- A token cannot be cancelled on its own. Use a short duration, and check in a policy what can change sooner, such as a blocked account.

Tokens from another program also work. They need the algorithm HS256, the same issuer and audience, and an expiry date. If a route needs a role, they also need it in the claim `role`. When that program signs with RS256 or ES256, [use its public keys](#public-keys).

## Replace the keys {#keys}

`http.use_jwt_keys(server, issuer, audience, read)` receives a function that returns one `id:secret` on each line. The first key signs new tokens, and all of them check the tokens that arrive.

```text
2027-01:<random secret of at least 32 bytes>
2026-12:<the previous secret>
```

1. Put the new key on the first line and keep the previous one below it.
2. Wait until the tokens of the previous key expire.
3. Remove the previous key.

In the example, `vela run . --quiet -- rotate second` does the first step. The next rotation removes the oldest key, so leave more time between two rotations than a token lasts.

The server reads the keys again every minute. It also reads them when a token names a key that it does not know, at most once every ten seconds, so several servers can share the keys. A removed key can work for one more minute.

If the keys cannot be read or a line is not valid, the server uses the previous ones for one hour at most and writes a warning without the secrets. A key that you removed or changed stops working anyway, so an empty text refuses every token. At the start, the same problem stops the program.

- Only the user of the server should be able to read the file. Do not add it to the repository.
- Replace the file in one step, as the example does. A server that reads half of a file could take an incomplete secret.
- The function can also read a secret manager. Requests wait for it, so it must answer quickly.

## Accept tokens signed with RS256 or ES256 {#public-keys}

With HS256, a server that can check a token can also create one. With RS256 or ES256, the program that signs keeps a private key and your server only has the public one. Use them when another program does the login, or when several services accept the same tokens.

::: info After Vela 0.14.0
`http.use_jwt_public_keys` needs a version later than 0.14.0.
:::

```vela
include vela.core.http as http;
include vela.core.io as io;

fn main() -> Int {
    let server = http.create_server("127.0.0.1", 8080);
    http.use_jwt_public_keys(server, "https://login.example", "invoices-api", fn() -> Text {
        return io.read_text("keys.txt");
    });
    http.route(server, "GET", "/me", fn(req: HttpRequest) -> HttpResponse {
        return http.response(200, req.subject);
    });
    return http.run(server);
}
```

The function returns one `id:algorithm:key` on each line. The id is the `kid` of the tokens.

```text
2027-01:ES256:<public key in Base64, on one line>
2026-12:RS256:<the previous public key>
```

Get the third part from a private key or from a file that starts with `BEGIN PUBLIC KEY`:

```sh
openssl pkey -in private.pem -pubout -outform DER | openssl base64 -A
openssl pkey -pubin -in public.pem -outform DER | openssl base64 -A
```

| Algorithm | Key |
| --- | --- |
| `RS256` | RSA of 2048 to 4096 bits |
| `ES256` | The curve P-256 |

- Each key accepts only the algorithm on its line. A token whose header says another one receives 401, also with `none` or `HS256`. So does a token with the header `crit`, because the server knows no critical header.
- A token needs the issuer and the audience of the server, and an expiry date. If a route needs a role, the token also needs it in the claim `role`. A token without `kid` is checked with all the keys of its algorithm, which takes longer, so prefer tokens with it.
- Use an audience that the other program writes only in the tokens for this API. The server does not look at the header `typ`, so another kind of token with the same audience also works.
- The server reads the keys again [as it does with secrets](#keys). To change a key, add the new one and check that every server accepts a token signed with it, which can take a minute. Only then let the other program sign with it. Remove the previous one when its tokens have expired.
- `http.issue_token` fails on this server, because it has no private key.
- Only somebody you trust should be able to change the file. A public key is not a secret, but whoever adds one can sign tokens.

## Limit the requests of each client {#limits}

```vela
http.rate_limit(server, 300, 60);
http.rate_limit(server, 5, 60, "/api/login");
```

The first line lets each client send 300 requests a minute to the complete server. The second one allows 5 to `/api/login` and the paths below it, which slows down somebody who guesses passwords. A request counts in every limit that includes its path.

A client is an IPv4 address or an IPv6 network of 64 bits, which is what a home or a company receives. A client over the limit gets 429, `{"error":"too_many_requests"}` and the header `Retry-After` with the longest time to wait in seconds. The counts are in the memory of the process: with two servers, each one applies its own limit.

## Run behind a proxy {#proxy}

Behind nginx or a load balancer, every request arrives from the address of the proxy, and all the clients share one limit. Say which one is the proxy:

```vela
http.trust_proxy(server, "10.0.0.1");
```

The server then reads the address and the protocol of the client from `X-Forwarded-For` and `X-Forwarded-Proto`, only when the request arrives from that address. It ignores them in the others, because everybody can write them. Use a network, such as `172.18.0.0/16`, when the address of the proxy changes, and check that no client is in it. For several proxies in a chain, call the function once for each one. The proxy must add the address to the header, as `proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;` does in nginx.

## Protect browsers {#browser-headers}

Every answer has `X-Content-Type-Options: nosniff`. `http.use_security_headers(server)` adds these:

| Header | Effect |
| --- | --- |
| `Content-Security-Policy: default-src 'none'; frame-ancestors 'none'` | An answer cannot load scripts or appear inside another page |
| `Referrer-Policy: no-referrer` | The browser does not send the address of the page to other sites |
| `Strict-Transport-Security: max-age=31536000` | Only with HTTPS: the browser does not use HTTP with that domain again for one year |

A route that returns a page chooses its policy with `http.with_header(response, "Content-Security-Policy", "default-src 'self'")`. Swagger already has its own. Call the function when the complete domain works with HTTPS, because a browser does not forget the last header until the year ends.

## Stop work that nobody waits for {#cancellation}

`req.cancellation` is cancelled when the client closes the connection. Pass it to operations that wait, such as `concurrent.sleep_async(1, req.cancellation)`, or check it in a long loop with `concurrent.is_cancelled(req.cancellation)`.

`http.stop` accepts no more requests and lets the current ones finish.

## Test under load {#load}

One test keeps 24 clients busy while the keys change every 100 ms and other clients leave before their answer. It checks every answer, that the abandoned requests stop and that the memory does not grow. It lasts five seconds, or longer when you say so.

::: code-group

```powershell [PowerShell]
$env:VELA_LOAD_SECONDS = "180"
dotnet test tests/Vela.Http.Runtime.Tests -c Release --filter LoadTests
Remove-Item Env:VELA_LOAD_SECONDS
```

```sh [sh]
VELA_LOAD_SECONDS=180 dotnet test tests/Vela.Http.Runtime.Tests -c Release --filter LoadTests
```

:::

The clients and the server share one computer, so the test finds mistakes and does not measure capacity. Measure your own API on its own server before you publish it.
