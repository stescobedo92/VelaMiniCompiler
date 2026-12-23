---
title: Protect an API
description: Decide who can call each route with roles, policies and tokens, and replace the signing keys without a restart.
---

# Protect an API

A server with JWT keys answers 401 to every request without a valid token. Then each route of a controller says who else can call it. You can also give tokens from your own login, and replace the keys while the server runs.

::: info After Vela 0.7.0
`@policy`, `@anonymous` and the functions of this page need a CLI built from the current source. Version 0.7.0 supports `http.use_jwt` with one fixed secret, and `@role`.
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

These attributes belong to controllers. Routes added with `http.route`, health checks and Swagger need a valid token when the server has keys. Use another server on another port for a health check without a token.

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

Tokens from another program also work. They need the algorithm HS256, the same issuer and audience, an expiry date, and the roles in the claim `role`.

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
