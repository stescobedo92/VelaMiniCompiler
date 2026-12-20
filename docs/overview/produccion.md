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
| Solution | 1,155 tests passed, 0 failed and 1 skipped across 13 test projects | The skipped test depends on the external service `httpbin.org`. |
| Examples | `check` passed on 39 files and 9 packages. The negative example `diagnostics.vela` exited with code 1. | Static checks cover part of runtime behavior. |
| Compiler and CLI | Solution build, catalog signature verification, SDK discovery and five adapters | Discovery alone leaves connections and per-platform distribution untested. |
| Packages | Two workspace members, cross-file imports, visibility, cycles, error locations and syntax reuse | Editor navigation needs its own tests. |
| Inventory | Two tests covering the last item and invalid quantities. Windows x64 Native AOT executable printed `7`. | One console application. |
| Tasks API | Three tests covering JSON, SQLite transactions, HTTP, OpenAPI and CRUD. The published executable ran and the browser displayed indented live Swagger responses. | Loopback and test data. Sustained load, high availability and public access remain untested. |
| HTTP + SQLite publishing | `win-x64` in effective `framework-dependent` mode | Install the compatible runtime and distribute the output directory. |
| PostgreSQL | [PostgreSQL 17.12 integration test](./support#transactions) with a temporary table, parameters, typed reads, rollback and commit | One local connection. Pooling, failover and concurrent workloads require further checks. |

### Understanding 100% coverage {#como-interpretar-el-100}
`vela test . --coverage` counts **executed statements**. The API reported these results.

| File | Statements executed | Coverage |
| --- | ---: | ---: |
| `src/data/repository.vela` | 19 of 19 | 100% |
| `src/web/routes.vela` | 62 of 62 | 100% |
| `src/main.vela` | 7 of 14 | 50% |
| `tests/tasks.vela` | 63 of 63 | 100% |
| **Report total** | **151 of 158** | **95.6%** |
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

When an application includes GUI, HTTP, GraphQL, gRPC, SQLite or PostgreSQL and requests Native AOT, Vela selects framework-dependent mode. The development CLI reports the effective mode. The compiler's own packaging is independent of the application's packaging. See [Vela targets](/guides/targets) and [Native AOT limitations](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/).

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
