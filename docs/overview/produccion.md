---
title: "Production readiness"
description: "Interpret Vela test coverage, check deployment requirements and assess API readiness for a specific environment."
---

# Production readiness

**No certification covers every Vela application in production.** The checks below show which operations worked on a specific platform with specific inputs. Use them to decide how much of your application they cover.

## Evidence from this review {#evidencia-de-esta-revision}
Local baseline on December 20, 2026, using Windows x64, .NET SDK 10.0.403, Release configuration and the [development examples](https://github.com/stescobedo92/VelaMiniCompiler/tree/master/examples/packages).

| Component | Verification | Limits |
| --- | --- | --- |
| Solution | 1,231 tests passed, 0 failed and 1 skipped across 13 test projects | The skipped test depends on the external service `httpbin.org`. |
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
| Transport | Configure TLS and the proxy for your environment. Limit Swagger exposure, allowed origins, request size, frequency and duration. |
| Data | Use SQL parameters. Test upgrades from the previous schema, transaction rollback and recovery from a verified backup. Use a connection per unit of work or synchronize shared access. |
| Operations | Measure latency, errors, saturation and memory under expected load. Separate liveness from database readiness. Keep credentials and sensitive bodies out of logs. |
| Distribution | Test on a clean machine. Keep the previous version, configuration and a tested rollback procedure. |

Review [ASP.NET Core security](https://learn.microsoft.com/en-us/aspnet/core/security/?view=aspnetcore-10.0), [SQLite backups](https://www.sqlite.org/backup.html) and [Vela security](/reference/security) for further guidance.

## Open questions {#que-sigue-pendiente}
To compare Vela to .NET, C++ or Rust for a specific project, measure the same program in the same environment with identical inputs. Record cold and warm builds, startup, distribution size, memory and latency under load. Performance parity and memory ownership guarantees remain unproven. See the [compiler roadmap](./evolucion).
