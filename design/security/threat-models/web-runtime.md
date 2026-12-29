# Threat model: HTTP, GraphQL and gRPC

Covers `Vela.Http.Runtime` (Kestrel server, client, JWT, policies, CORS, cookies, rate limits,
TLS, WebSocket, SSE, Swagger page, GraphQL) and `Vela.Grpc.Runtime`.

## What it protects
Availability and integrity of a Vela HTTP/gRPC/GraphQL server against remote clients; secrecy of
JWT keys and tokens; integrity of authorization (filters before answers, policies on every entry
point); safety of the HTTP client against a hostile server (redirects, TLS, size/time limits).

## Who can attack and from where
| Entry point | Trust boundary | Attacker |
| --- | --- | --- |
| HTTP routes, bodies, headers | network → server | remote client |
| GraphQL `/graphql` (POST/GET/SSE) | network → resolver engine | remote client; hostile query |
| gRPC methods (unary/stream) | network → service | remote client; hostile protobuf |
| JWT tokens, `kid`, key files | network/FS → auth | token forger; key-file writer |
| WebSocket / SSE | long-lived connection | remote client |
| HTTP client redirects/TLS/body | hostile server → client | hostile server a Vela client calls |
| Swagger UI/JSON | network → page | remote client |

## Threats and controls
| Threat | STRIDE | Control | Test | State |
| --- | --- | --- | --- | --- |
| GraphQL: many fields read a large argument, or many names have a large text | D | the arguments that the fields read have a limit: 10 times what the request sends, and 1 MiB more (`GraphqlContext.cs`). A name has 256 characters at most (`GraphqlParser.cs`), and a response has a limit of size, which counts when the answer is written, after the fields ran (`GraphqlResponse.cs`) | `AFieldCannotReadALargeVariableManyTimes`, `FragmentsCannotCompareLargeArgumentsManyTimes`, `ANameHasALimit`, `AResponseHasALimitOfSize` | covered (RT-04, RT-06, RT-07) |
| Open WebSockets and event streams use up the places of `http.set_concurrency`, or the connections of the server | D | the limit counts every request until it ends (`VelaHttpPerformance.cs:28-47`), and it is off unless the program sets it. A limit of connections belongs in the proxy | `ConcurrentRequestsHaveABoundedAdmissionLimit` | accepted: [open limits](../../../docs/overview/produccion.md) |
| Values of JSON, GraphQL or headers as keys of a map | D | see [the runtime](runtime.md) | see there | covered |
| JWT `alg` confusion / `none` / `kid` abuse / weak secret | S | fixed alg per key type, `crit` refused, unknown `kid`→no key, ≥32 B — `JwtKeys.cs:85-120,195-350` | `AServerWithSecretsAcceptsOnlyHs256`, `ACriticalHeaderIsRefused` | covered |
| Missing-auth route exposed | E | fallback policy requires a user on every route incl. 404/Swagger/GraphQL; start fails if role route lacks JWT — `VelaHttpServer.cs:161-164`, `VelaHttpPipeline.cs` | `HeadersAwareRoute_CanAuthenticateAndErrorsStayGeneric`, `TheSystemThatChecksTheServerNeedsNoToken` | covered |
| Response splitting / header injection | T | CR/LF/control rejected — `VelaHttpRoutes.cs:209-244` | `AValueCannotAddAHeaderToARequest` | covered |
| Oversized body | D | real-byte cap, default 1 MiB, 413 — `HttpBody.cs:32-74` | `ABodyOverTheLimitDoesNotReachTheHandler` | covered |
| CORS over-permissive / credentialed | S | exact single origin, no credentials — `VelaHttpPipeline.cs:350-355` | `PreflightAndRateLimitsApplyToReadiness`, `APageOfAnotherOriginCannotOpenAWebSocket` | covered |
| Rate-limit bypass / proxy spoofing | S | IPv4 / IPv6-/64 key, no /0 proxy, `ForwardLimit`=#proxies — `VelaHttpPipeline.cs:260-276,391-446` | `EachClientOfATrustedProxyHasItsOwnLimit`, `AClientCannotChooseItsAddress`, `AProxyIsAnAddressOrANetwork` | covered |
| Plaintext transport / server fingerprint | I | TLS ≥1.2, no Server header — `VelaHttpServer.cs:191-197` | `TheServerNeedsTls12` | covered |
| WebSocket cross-origin / oversized / bad UTF-8 | S/D | Origin refused unless configured, message cap, strict UTF-8 — `VelaHttpPipeline.cs:567-611` | `APageOfAnotherOriginCannotOpenAWebSocket`, `WebSocketReassemblesFragmentedUtf8AndLimitsMessageSize` | covered |
| Client: redirect credential leak / body replay / TLS bypass | I | public-header allow-list, no cross-origin body replay, 50-cap, no TLS override — `VelaHttpClient.cs:224-356` | `RedirectsCannotReplayABodyAtAnotherOrigin`, `Send_StripsSensitiveHeadersOnCrossOriginRedirect` | covered |
| gRPC: policy gaps, oversized/tiny-part messages, reflection | D/E | `CheckAsync` on every method (health `isOpen`), 4 MiB cap, depth 100, no reflection — `GrpcMethods.cs:262-266`, `ProtoReader.cs:199-289`, `VelaGrpcServer.cs:263` | `ChecksRunBeforeEveryMethodExceptHealth`, `LargeMessagesAreRejected` | covered |
| Swagger XSS / cross-origin | T | `textContent`, constant HTML, CSP, same-origin — `VelaSwaggerUi.cs`, `VelaSwagger.cs:193-200` | `SwaggerEndpoints_ServeOfflineUiAndJson` | covered |
| Error detail disclosure | I | generic `internal_error` 500 — `VelaHttpPipeline.cs:474-478` | `HeadersAwareRoute_CanAuthenticateAndErrorsStayGeneric` | covered |

## Accepted limits
These are the limits: `issue_token` signs HS256 only; `use_tls` reads the
certificate once; gRPC client does not check revocation; `request_get`/`client_post` return an
error body as the answer; GraphQL introspection on by default; WebSocket handlers get no user and
there is no connection limit. GraphQL subscriptions/WebSockets do not re-check token expiry
mid-stream (`GraphqlEndpoint.cs`) — acceptable for short-lived tokens, worth noting for long ones.
