# Threat model: runtime of a program

Covers `Vela.Runtime` (unsafe/SIMD, collections, hashing, crypto, random, uuid, files,
processes, encoding, regex, JSON, compression, parallel, ABI codec), the SQL runtimes
(`Vela.Sqlite`, `Vela.Postgres`, `Vela.DuckDb`), `Vela.Yaml`, `Vela.Ui`, `Vela.App`.

## What it protects
Memory safety of generated code and its data (arrays, maps, SIMD, sorts, ABI buffers);
confidentiality/integrity of passwords, keys and secrets; integrity of SQL (parameter binding,
schema checks, migrations); availability against hostile parser input (JSON, YAML, regex, CSV,
protobuf, ABI) and against adversarial collection keys.

## Who can attack and from where
| Entry point | Trust boundary | Attacker |
| --- | --- | --- |
| `json.*`, `yaml.*`, `data.*` (regex/xml/hex/base64), ABI decode | untrusted bytes → runtime | hostile data to a parser |
| Decoded values put into `HashMap`/`HashSet`/sort keys | untrusted values → collection | remote client / hostile data |
| `system.exec` program + arguments | Vela program → OS process | user value reaching a command |
| `io.*` paths, `io.child` | Vela program → filesystem | user value reaching a path / local user |
| SQL text + bound params, migration dir | Vela program → DB | user value reaching SQL |
| `crypto.*`, `secret.*` | key/secret material → output/logs | local user; log reader |
| `Vela.App` JNI/JS host boundary | native host ↔ managed | malicious host events |

## Threats and controls
| Threat | STRIDE | Control | Test | State |
| --- | --- | --- | --- | --- |
| Keys chosen so that numbers share their hash in a map or a set | D | the hash of numbers, dates and `Uuid` uses a secret of the process (`VelaHashCollections.cs`, `VelaKeyComparer`) | `Collections_AreFastWithKeysThatShareTheirHash`, `EachComparer_HasItsOwnSecret` | covered (RT-01) |
| The same with `HashMap<Int, Int>` | D | no key is more than 16 places from its own. When a key does not fit, the map changes to a hash with a secret of the process (`VelaIntMap.cs`) | `ChosenKeysStayNearTheirSlot`, `ALongGroupOfKeysDoesNotSlowTheOtherSearches`, `AKeyAtTheLimitOfASearchIsFound` | covered (RT-08) |
| The same in the maps of a gRPC message | D | `VelaHashMap.ForInput` always uses the comparer with a secret | `KeysThatShareTheirHashAreNotSlow` | covered |
| The same with keys of several values: tuples, records, structs, enums and optional values | D | their hash uses a secret too, also behind an interface or `Any` (`VelaHash.cs`, `VelaHash.Tuples.cs`, `VelaKeyComparer.cs`) | `KeysWithSeveralValues_DoNotShareTheirHash`, `KeysWithTheSameSum_DoNotShareTheirHash`, `AMapIsFastWithKeysThatShareTheirHashInDotNet` | covered (RT-05) |
| `system.exec` waits for a process that the program left in the background | D | the time limit includes the output (`VelaSystem.cs`) | `AProcessInTheBackgroundDoesNotExtendTheTimeLimit`, `TheOutputOfAProcessInTheBackgroundIsCapturedWithinTheTimeLimit` | covered (RT-02) |
| Half of a character in JSON ends the program | D/T | it is a format error that the program can handle (`VelaJson.cs`) | `AnEscapeWithHalfOfACharacterIsWrongInput` | covered (RT-03) |
| Out-of-range read/write in `unsafe`/SIMD/sort with lying comparer | T | bounds + positions-only sort writes — `VelaSorting.cs`, `VelaLoops.cs`, `VelaTables.cs` | sort/collection suites | covered |
| ABI decode of truncated/oversized payload | T/D | element/text caps, bounds-checked reader — `Interop/VelaAbiCodec.cs:15-16,239-257` | `FullTraversalRejectsIncompleteOrTrailingInput` | covered |
| SQL injection via params/migrations | T | positional bind, never interpolated — `VelaSqlite.cs:279-320`, `VelaPostgres.cs:208-223` | checked-sql tests | covered |
| PostgreSQL MITM (no `SSL Mode`) | S/I | default `VerifyFull`, GSS disabled, loopback exempt — `VelaPostgresTls.cs:36-52` | PR 31 tests | covered |
| Password/secret disclosure, weak hashing | I | PBKDF2-HMAC-SHA-256 600k, AES-256-GCM, `***` masking — `VelaPasswords.cs`, `VelaCrypto.cs:49-219`, `VelaSecret.cs` | `PasswordsUsePbkdf2WithSha256`, `ASecretHidesItsValue` | covered |
| Path traversal in file ops | T | `io.child` rejects separators/`..`/NUL/devices/links — `VelaFiles.cs:161-295` | files tests | covered |
| YAML/JSON bombs (depth, aliases, anchors) | D | 1 MiB + depth 32 + alias budget (YAML), depth 64 + dup/non-finite (JSON) — `YamlReader.cs:16-21,287`, `VelaJson.cs` | `TheDepthAndTheLengthHaveALimit` | covered |
| Regex backtracking | D | NonBacktracking + 250 ms + 4 KiB cap — `VelaData.cs:273-289` | data tests | covered |
| Temp-file exposure to other local users | I | Unix 0700/0600 modes, CreateNew — `VelaFiles.cs:63-120`, `AppHost.cs:88-98` | files tests | covered |

## Accepted limits
`FrozenMap` and `FrozenSet` keep the hash of .NET, and all the values of `Secret` have the same hash, so neither is for keys that a
client chooses (`docs/reference/security.md`). `vela.core.random`/`uuid` are not cryptographic (documented). DuckDB/SQLite extension loading is
left to the program/driver defaults (not altered here). ICU P/Invoke (`VelaCalendar.cs:127-133`)
is Windows-only, System32 search path. [Open limits](../../../docs/overview/produccion.md) has the ones that programs must know.
