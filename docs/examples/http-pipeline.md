---
title: "Controllers and request policies"
description: "Test a middleware chain, check readiness and exercise an authenticated endpoint with separate server configurations."
---

# Controllers and request policies

Use the [0.11.0 source tree](./#setup). The same file contains **two servers**. `vela test` starts a short-lived API on a free port. `vela run` starts a different server on `8093` with a JWT-protected profile.

## Follow a request through the filters {#filters}

~~~sh
vela test examples/integration/web-pipeline.vela
~~~

<<< @/../examples/integration/web-pipeline.vela

| Request in `pipeline` | Result | Why |
| --- | --- | --- |
| `GET /api/items/0` | `403` | The synchronous filter returns early. |
| `GET /api/items/1` | `403` | The async filter rejects this path. |
| `GET /api/items/22` | `200` | The controller reads the path parameter and returns `22`. |
| `GET /health/ready` | `204` | The readiness function returns true. |

Add this assertion to `pipeline` before its closing brace and rerun the test. It covers the missing integer path in `find`.

~~~vela
assert http.request_get_detailed(url + "/api/items/abc", "", 5000).status == 400;
~~~

## Start the administration endpoint {#access}

For a local negative test, use a new PowerShell 7 session and generate a temporary key. This server listens on loopback. Stop it with Ctrl+C.

~~~powershell
$env:VELA_JWT_SECRET = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
try {
  vela run examples/integration/web-pipeline.vela
} finally {
  Remove-Item Env:VELA_JWT_SECRET
}
~~~

In another terminal, inspect the HTTP status.

~~~powershell
$response = Invoke-WebRequest http://127.0.0.1:8093/private/profile -SkipHttpErrorCheck
$response.StatusCode
~~~

Expect `401` without a token. For an authenticated integration, configure the same secret in a trusted test issuer and in the server. The example expects HS256, issuer `vela-demo`, audience `admin-api` and an unexpired token. A caller with a valid token and no `admin` role receives `403`. A valid administrator receives `200` and `{"ok":true}`. The tests below generate their own credentials and cover both outcomes.

## Test CORS, limits, TLS and WebSockets {#transport}

~~~sh
dotnet test tests/Vela.Http.Runtime.Tests/Vela.Http.Runtime.Tests.csproj -c Release --filter FullyQualifiedName~PipelineTests
~~~

The [five transport tests](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/tests/Vela.Http.Runtime.Tests/PipelineTests.cs) cover startup with a missing authentication policy, bearer roles, CORS preflight and rate limiting, fragmented WebSocket messages and an HTTPS listener with its own certificate.

- `allow_origin` expects an exact origin. The sample permits `https://client.example`. The limit is 10 requests per remote IP in a 60-second window. Excess requests get `429`.
- The test server maps `/chat` to a text handler that replies with `ack:` followed by the message. The administrator server registers only the protected controller.
- Configure `http.use_tls(server, pfxPath, password)` before starting a TLS listener. Keep certificate credentials external. Review [deployment checks](../overview/produccion) and [the complete REST application](../overview/tareas) before deploying.
