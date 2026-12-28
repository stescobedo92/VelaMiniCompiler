---
title: "Production readiness"
description: "Interpret Vela test coverage, check deployment requirements and assess API readiness for a specific environment."
---

# Production readiness

**No certification covers every Vela application in production.** The checks below show which operations worked on a specific platform with specific inputs. Use them to decide how much of your application they cover.

## Where 0.9 fits {#where-0-9-fits}

| Program | Our advice |
| --- | --- |
| Command-line programs, internal tools, data jobs | Use it, with tests of your own. |
| Small and medium HTTP services | Use it after a test with your own load, and read [the open limits](#open-limits). |
| Payments, medical data, systems that must not stop | Wait for 1.0. Nobody outside the project has reviewed the security of Vela yet. |

The language can still change before 1.0. The [changelog](../release/changelog) names each change that breaks a program.

## Evidence from this review {#evidencia-de-esta-revision}
Local baseline on Windows x64 in the Release configuration, with the [development examples](https://github.com/stescobedo92/VelaMiniCompiler/tree/master/examples/packages).

| Component | Verification | Limits |
| --- | --- | --- |
| Solution, December 23, 2026 | 3,137 tests passed, 0 failed and 1 skipped across 15 test projects, with .NET SDK 10.0.405 | The skipped test depends on the external service `httpbin.org`. |
| Examples | Ten integration tests and five workspace tests. PostgreSQL runs separately. | [Reproduce the examples](./development) with the compiler at the same revision. |
| Compiler and CLI | Solution build, catalog signature verification, SDK discovery and eight adapters | Discovery alone leaves connections and per-platform distribution untested. |
| Packages | Two workspace members, cross-file imports, visibility, cycles, error locations and syntax reuse | Type names must still be unique within a compilation. |
| Inventory | Two tests covering the last item and invalid quantities. Windows x64 Native AOT executable printed `7`. | One console application. |
| Tasks API | Three tests covering JSON, SQLite transactions, HTTP, OpenAPI and CRUD. The published executable ran and the browser displayed indented live Swagger responses. | Loopback and test data. Sustained load, high availability and public access remain untested. |
| HTTP + SQLite publishing | On Windows x64, the default framework-dependent bundle was 3.62 MiB. [Explicit Native AOT](./development#aot) produced an 18.72 MiB bundle. Both served Swagger and the list route. | Both exceed the 3 MiB size target. The native smoke test checks creation and retrieval with a disposable database. Include the migrations separately. |
| SQLite and Native AOT | [Windows x64 binary](./development#aot) with nested records and reversible migrations | The 5.21 MiB bundle exceeds the 3 MiB target. |
| Editor | Cross-file definitions, references and rename with unsaved changes | The test leaves same-named symbols in other modules untouched. |
| Authorization | Vela controller with JWT returned 401 without a token, 403 with a reader role and 200 with an admin role. | Temporary issuer and keys on the test machine. |
| PostgreSQL | [PostgreSQL 17.12 integration test](./support#transactions) with temporary tables, typed parameters, multiple rows, rollback, commit and inverse migrations | One local connection. Pooling, failover and concurrent workloads require further checks. |
| Optimizer of 0.9 | 351 random programs gave the same 9,531 results and 179,134 failures with the optimizer and without it. For 0.9.1, 253 programs with random loops over arrays gave the same 52,421 results and 37,822 failures. For 0.10.0, 5,349 random [parallel loops](../guides/parallel) that the compiler accepts gave the same results forwards, backwards and on several cores. For 0.12.0, 342 random simulations with objects in lists gave the same 60,501 results and 15,959 failures, and 687 programs with random sums gave the same results. For 0.13.0, 158 programs with random products, sums, rows and repetitions gave the same 14,661 results and 21,661 failures. For 0.14.0, 556 programs with random lists of lists, tables and sums of whole numbers gave the same 167,912 results and 37,581 failures | Random programs use numbers, arrays, functions and loops. They do not use the network or databases. |
| HTTP server under load | 4.6 million requests in one minute on Linux, while the keys changed and clients left. The memory grew 4.6 MB. | Client and server on the same computer. |
| Programs of 0.8.1 | A REST API with 32 tests and a library with 51 tests pass with 0.9 | The API needed [one change in its filter](../release/changelog#v0-9-0). |
| [Performance](./performance) | Nineteen programs and an HTTP server, compared with C++, Rust, Go and C# | One Windows computer. |
| [Vela 0.8.0](../release/changelog#v0-8-0) | [One application for the web, Android and the desktop](../guides/apps), typed [GraphQL](../guides/graphql) and [gRPC](../guides/grpc), [access policies](../guides/protect-api) and a [signed package registry](../guides/publish-packages) | The macOS desktop with a real window, a physical phone and iOS remain unverified. |
| [Vela 0.7.0](./next) | [Apps and firmware](./platforms), ABI checks, typed YAML and live schema comparisons | Android ARM64 execution and hardware timing remain unverified. |
| [Vela 0.6.0](./release-06) | Native YAML, checked SQL, C17, C++17, Chrome, Node and WASI Preview 1 | Six scalar types and flat record inputs on the portable path. |

### Understanding 100% coverage {#como-interpretar-el-100}
`vela test . --coverage` counts **executed statements**. The API reported these results.

| File | Statements executed | Coverage |
| --- | ---: | ---: |
| `src/data/repository.vela` | 19 of 19 | 100% |
| `src/web/routes.vela` | 62 of 62 | 100% |
| `src/main.vela` | 7 of 14 | 50% |
| `tests/tasks.vela` | 67 of 67 | 100% |
| **Report total** | **155 of 162** | **95.7%** |
| Application code excluding tests | 88 of 95 | 92.6% |

The runner replaces `main` to control the port and connection. The seven startup statements ran separately in the executable. The report does not measure every branch, combination of inputs, race condition or crash recovery path.

## Repeat the checks {#repetir-las-verificaciones}
Run these commands in the repository root with the [development CLI](./modulos#preparar-la-cli).

~~~powershell
dotnet build Vela.slnx -c Release
dotnet test Vela.slnx -c Release --no-build
dotnet $vela doctor
dotnet $vela workspace check examples/packages
dotnet $vela workspace test examples/packages
Push-Location examples/packages/tasks-api
try {
    dotnet $vela test . --coverage
    dotnet $vela build . --mode framework-dependent
} finally {
    Pop-Location
}
~~~

The project generates `coverage/coverage.json`. Inspect the [installer tests](https://github.com/stescobedo92/VelaMiniCompiler/actions/workflows/package-smoke.yml) and [CI workflow](https://github.com/stescobedo92/VelaMiniCompiler/actions/workflows/ci.yml) for the revision you are evaluating. Local and remote results may differ. Keep the commit ID, platform, SDK versions, coverage report and tested artifact.

## Choose a publishing mode {#elegir-como-publicar}
| Mode | What to distribute | When to use |
| --- | --- | --- |
| `native-aot` | Native artifact and any required external libraries | Compatible CLIs and libraries. Check the host and native toolchain. |
| `framework-dependent` | Published directory and a compatible runtime on the target | Example API, GUI and other projects with adapters |
| `single-file` | Self-contained executable and external application files | Bundle the runtime in one file. Keep migrations, configuration and data separate. |

Vela 0.6.0 selects the shared runtime for some adapters when AOT is requested. Since Vela 0.7.0, `--mode native-aot` must produce a native binary or fail. Before deployment, run that binary on the target OS, ship all native dependencies and validate desktop behavior with a real window. See [adapter tests](./next#adapters) and [Native AOT limitations](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/).

## Before exposing an API {#antes-de-exponer-una-api}
| Area | Suggested acceptance criteria |
| --- | --- |
| Access | Define who can read and change each resource. Test anonymous callers and users without permission. A Bearer description in Swagger only supplies metadata. |
| Transport | Configure TLS and [the proxy](../guides/protect-api#proxy) for your environment. [Limit the requests of each client](../guides/protect-api#limits), and turn on [the headers that protect browsers](../guides/protect-api#browser-headers). Decide who can open Swagger. |
| Data | Use SQL parameters. [Encrypt the connection to PostgreSQL](../guides/data#postgres-tls). Test upgrades from the previous schema, transaction rollback and recovery from a verified backup. Use a connection per unit of work or synchronize shared access. |
| Operations | Measure latency, errors, saturation and memory under expected load. Separate liveness from database readiness. Keep credentials and sensitive bodies out of logs. |
| Distribution | Test on a clean machine. Keep the previous version, configuration and a tested rollback procedure. |

Review [ASP.NET Core security](https://learn.microsoft.com/en-us/aspnet/core/security/?view=aspnetcore-10.0), [SQLite backups](https://www.sqlite.org/backup.html) and [Vela security](/reference/security) for further guidance.

## Open limits {#open-limits}

A review of the core library for 0.9 found 27 weaknesses, and 19 are closed. These are the others, with what to do meanwhile.

| Limit | What to do |
| --- | --- |
| A connection to PostgreSQL uses encryption only if the server offers it, and does not check the certificate | Write [`SSL Mode=VerifyFull`](../guides/data#postgres-tls) in the connection string. |
| `issue_token` signs with HS256 only, so whoever can check one of its tokens can also create one | Do not share the key with another service. To accept the tokens of another program, use [its public keys](../guides/protect-api#public-keys). |
| `use_tls` reads the certificate once | Restart the server after you renew it, or let a proxy handle TLS. |
| A gRPC client does not ask whether a certificate was revoked | Use certificates that last a short time. |
| `request_get` and `client_post` return the body of an error as if it were an answer | Use the functions that return an `HttpResponse`, and check `status`. |
| `vela.core.random` and the identifiers of `vela.core.uuid` are not secrets | Create tokens with `crypto.random_token`. |
| GraphQL introspection is on unless you turn it off | Call [`gql.introspection(schema, false)`](../guides/graphql) if the schema is private. |
| A WebSocket handler does not receive the user, and there is no limit of connections | Limit the connections in the proxy. |

## Open questions {#que-sigue-pendiente}

These points have no evidence yet:

- **Weeks of continuous work.** The load tests lasted seconds or minutes.
- **An external security review.**
- **HTTP performance on Linux and macOS.** The comparison ran on Windows.
- **The installers are not signed**, so Windows and macOS warn about an unknown publisher.

For your own project, measure the same program in the same environment with identical inputs. Record startup, distribution size, memory and latency under load. See the [compiler roadmap](./evolucion).
