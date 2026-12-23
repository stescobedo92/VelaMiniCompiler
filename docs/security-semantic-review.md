---
title: "Security and semantics review · October 29, 2026"
description: "Historical report on 21 fixes and the regression tests for Vela 0.4.0."
---

# Security and semantics review · October 29, 2026

This report covers source review, cross-checks and local tests on base revision `c4b83a9e32637a2af7dac5c188bb46ed3bdfc53e` for **0.4.0**. Severity reflects impact before the fix and depends on how inputs reach the application. The findings do not establish remote exploitability.

## Resolved issues {#fallos-corregidos}
| ID | Severity | Previous behavior | Fix and regression evidence |
| --- | --- | --- | --- |
| S01 | Medium | `Array<Item>(1)[0]` and structures with references returned uninitialized values as non-null. Later access raised CLR exceptions outside `catch VelaRuntimeException`. | [VelaArray](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.4.0/src/Vela.Runtime/VelaArray.cs) checks reads, enumeration and copies and tracks initialization. Numeric defaults, `None` and `Any = nil` remain valid. Tested in the runtime and generated code. |
| S02 | Medium | Comparisons of `Option<T>` with `nil` or another option, and equality for `Result` and structures, passed `check` but failed C# compilation. | The [emitter](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.4.0/src/Vela.Backend/CSharpEmitter.cs) checks presence for `nil` and uses value equality where needed. Operands run once and `Any` keeps identity. Tests cover execution, a user-defined `EqualityComparer` and invalid comparisons. |
| S03 | Low | An unused `catch` variable produced CS0168 when warnings counted as errors. | The [statement emitter](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.4.0/src/Vela.Backend/CSharpEmitter.Statements.cs) suppresses only CS0168 around the generated declaration. S01 compiles and runs such handlers. |
| S04 | Medium | `json.try_get_int` threw `InvalidOperationException` for null, string or Boolean properties. | [VelaJson](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.4.0/src/Vela.Runtime/VelaCoreModules.cs) checks the number kind and returns `None` for incompatible types or ranges. Parameterized tests cover these cases. |
| S05 | Medium | Queries after `Close()` could reach `_connection = null` without a disposal check. | [SQLite](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.4.0/src/Vela.Sqlite.Runtime/VelaSqlite.cs) and [PostgreSQL](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.4.0/src/Vela.Postgres.Runtime/VelaPostgres.cs) unify closing and disposal and raise `VelaIoException`. SQLite ran in memory. The PostgreSQL build passed and integration depended on external configuration. |
| S06 | Medium | Releasing a stale or foreign task handle could cancel the active task in the slot before rejecting the handle. | [VelaTaskHandleTable](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.4.0/src/Vela.Runtime/Interop/VelaTaskHandleTable.cs) verifies identity before side effects and retains the token until completion. Tests cover invalid owner, type and generation. Remote exposure was unproven. |
| S07 | Medium | A throwing `Dispose` left a live slot with zero references, risking overflow on release. | [VelaHandleTable](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.4.0/src/Vela.Runtime/Interop/VelaHandleTable.cs) invalidates the slot before cleanup, reports errors and continues releasing other resources. Tests cover failed sync and async cleanup. |
| S08 | Medium | Missing required LSP IDs, incorrect field types and invalid framing led to unhandled exceptions. | [LspServer](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.4.0/src/Vela.LanguageServer/LspServer.cs) checks envelopes, parameters, JSON and framing. It returns JSON-RPC errors or closes unrecoverable frames. Limits are 16 MiB per body and 8 KiB per header section. Tests used local stdio. |
| S09 | Low | Commas inside GraphQL string arguments broke JSON. Some resolver results were classified by their first character. | [VelaGraphql](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.4.0/src/Vela.Http.Runtime/VelaGraphql.cs) parses the documented scalar subset, consumes the document before resolution and serializes the result. Tests cover commas, escapes, Unicode and unsupported syntax. |
| S10 | High | Restoring a name and version from a second registry reused cached files from the first. | [Package cache](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.4.0/src/Vela.Packages/VelaPackageCache.cs) and [restore](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.4.0/src/Vela.Packages/VelaRestoreClient.cs) isolate by registry URI. Tests use two file registries and two mock HTTP registries with distinct contents. |
| S11 | High when using TUF | Metadata responses with HTTP 500 or 403 were interpreted as missing signatures and allowed restore. | [Restore](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.4.0/src/Vela.Packages/VelaRestoreClient.cs) requires both endpoints to return 404 for absence. Other errors and partial metadata abort before saving. Tests cover file and mock HTTP sources. |
| S12 | Medium | `signed: null`, missing required fields and null TUF collection elements reached internal dereferences. | [TufVerifier](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.4.0/src/Vela.Packages/Tuf/TufVerifier.cs) and the [JSON context](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.4.0/src/Vela.Packages/Tuf/TufJsonContext.cs) check nullability, required fields and collections and raise `TufVerificationException`. Tests use malformed inputs. |
| S13 | Medium | HTTP could resolve `^1.0.0` and `~1.0.0` to the exact base version even with a higher compatible version available. | [Restore](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.4.0/src/Vela.Packages/VelaRestoreClient.cs) reserves direct lookup for exact versions and resolves ranges through the index. Tests compare file and HTTP behavior. |
| S14 | High | The registry allowed anonymous publishing and overwriting existing versions. | Publishing requires an administrator key and HTTPS. Without a key it is read-only. Atomic installation returns 409 for existing versions. Tests use Kestrel. |
| S15 | High | A downloaded root authenticated itself, allowing registry identity substitution. | An independent `--trusted-root` establishes initial trust. Per-registry persistence and sequential rotation require both root thresholds. Substitutions and version jumps fail. |
| S16 | High | The client lacked persistent state to detect metadata rollback or a downgrade to unsigned packages. | Atomic persistence under an interprocess lock tracks versions and target digests. Expiry and validation failures block restore. `--allow-unsigned` requires complete metadata absence and cannot override trust. |
| S17 | High | Reusing extracted packages missed local cache modifications. | Each signed restore checks the archive against current targets, reconstructs contents, downloads corrupt archives again and verifies manifest identity. |
| S18 | High | Archives could consume excessive resources or contain ambiguous paths and links. | Limits cover compressed and extracted bytes, entries, real extraction size and publishing concurrency. Preflight checks reject path collisions, links and special files. |
| S19 | Medium | TUF canonicalization truncated Unicode and unexpected JSON index types could leak raw exceptions. | Strict UTF-8, duplicate key rejection, schema checks and controlled errors. Limits cover metadata, rotations and elapsed time. |
| S20 | Low | A formatter test relied on checkout line endings and failed on Windows. | LF and CRLF cases check canonical LF output and idempotence. |
| S21 | Low | The `--check-file` integration test rebuilt the server, then read stdout and stderr sequentially without a timeout. The suite could hang. | The test runs the built binary, drains both streams concurrently and stops the process on timeout. |

## Scope and limits {#alcance-y-limites}
- The metadata implementation covers roots and targets. TUF timestamp, snapshot and delegation roles remain outside its scope. Deleting local trust state removes rollback history.
- The review covered the first registry server, which had one administrator key and separate `.vlpkg` and `.vpkg` protocols. A server with accounts and one archive format replaced it. See [registry security](./registry-security). Restrict registry and cache directories to trusted users through operating system permissions.
- This review did not include external exploitation, load tests or a full dependency audit. Additional defects may remain.

## Technical references {#referencias-tecnicas}
Sources consulted through Context7 for these fixes include [.NET nullability and arrays](https://learn.microsoft.com/dotnet/csharp/nullable-references), [System.Text.Json nullability](https://learn.microsoft.com/dotnet/standard/serialization/system-text-json/nullable-annotations), [required properties](https://learn.microsoft.com/dotnet/standard/serialization/system-text-json/required-properties), [TUF initial trust and rotation](https://github.com/theupdateframework/specification/blob/master/tuf-spec.md) and [ASP.NET Core rate limiting](https://learn.microsoft.com/aspnet/core/performance/rate-limit).

Local reproductions used test data. Permanent regressions are in Backend, Runtime, Packages, LanguageServer, HTTP, SQLite, PostgreSQL, CLI and Registry.Server.

## Verification {#verificacion}
The review used .NET SDK 10.0.403 and runtime 10.0.14.

```text
dotnet build Vela.slnx --configuration Release --verbosity quiet -m:1
dotnet test Vela.slnx --configuration Release --no-build --no-restore --verbosity minimal -m:1 --blame-hang-timeout 90s --blame-hang-dump-type none
```

- The Release build had zero errors and zero warnings.
- **516 tests passed, 0 failed and 1 was skipped** across 12 projects. Backend 86, CLI 12, Core 36, gRPC 1, HTTP 53, LanguageServer 72, Packages 151, PostgreSQL 3, Registry.Server 28, Runtime 62, SQLite 4 and UI 8.
- Native AOT publishing for `win-x64` passed. The executable analyzed Vela code and restored signed packages with initial and persisted trust.
- `mint broken-links` found no broken links. All 20 pages of the 0.4.0 site built.
- The skipped check was an external HTTPS test. The PostgreSQL smoke test returned early without `POSTGRES_TEST_CONNECTION_STRING`, so its result did not establish live integration in that review.
- The SDK ran build and test separately. S21 resolved the LSP hang with all tests still enabled.
- Changes received cross-review and passed `git diff --check`.
