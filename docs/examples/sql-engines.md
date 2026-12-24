---
title: "SQL on three database engines"
description: "Compare parameter binding, typed results, schema drift and rollback with SQLite, DuckDB and PostgreSQL."
---

# SQL on three database engines

Start at the [0.12.0 repository root](./#setup). SQLite and DuckDB use in-memory databases here. PostgreSQL needs an isolated test environment.

| Goal | Start with | What to verify |
| --- | --- | --- |
| Store application data | [SQLite](#sqlite) | Bound values, typed reads, reversible migrations |
| Analyze a batch | [DuckDB](#duckdb) | Ordered results across 4,105 rows |
| Coordinate writes | [PostgreSQL](#postgres) | Commit, rollback and recovery after a promotion |

## SQLite from one row to a migration {#sqlite}

~~~sh
vela run examples/db-sqlite.vela
~~~

<<< @/../examples/db-sqlite.vela

The query returns `[{"id":1,"body":"hello vela"}]`. Next, run the [basket and product tests](./data-formats#json) with the following SQL files. Keep each pair under `examples/integration/migrations`.

::: code-group

<<< @/../examples/integration/migrations/001_catalog.sql [001_catalog.sql]

<<< @/../examples/integration/migrations/001_catalog.down.sql [001_catalog.down.sql]

:::

~~~sh
cd examples/integration
vela run typed-data.vela
vela test checked-sql.vela
~~~

Expect `typed data OK` and two passing tests. The first program migrates, reverts, verifies a second revert has nothing to do, and migrates again. It also verifies that a name containing an apostrophe survives a bound insert.

### Detect a schema mismatch {#drift}

<<< @/../examples/integration/checked-sql.vela

Check the tests separately to distinguish query errors from database drift.

~~~sh
vela test checked-sql.vela --filter verify_queries
vela test checked-sql.vela --filter detects_drift_before_writes
~~~

- `verify_queries` creates typed records, selects a range, joins teams to tickets, counts and pages rows, then deletes two tickets. The [supported SQL subset](../overview/next#data) determines which literal statements can be checked.
- `detects_drift_before_writes` starts with a text ID where `Team` expects an integer. The write raises `VelaIoException` and the table stays empty. After creating the correct table, adding a column inside a transaction makes `matches_table` false. Rolling back restores the match.

For persistent CRUD, use the [Tasks repository and migration](../overview/tareas#migracion-y-acceso-a-datos).

## DuckDB and typed analytics {#duckdb}

Run from `examples/integration`. The last command returns to the repository root.

~~~sh
vela test analytics.vela
vela run analytics.vela
cd ../..
~~~

<<< @/../examples/integration/analytics.vela

Look for `DuckDB OK`. The test checks the row at index `4096`, reads a decimal amount of `-123` and compares a UUID, a date and a byte payload. The rolled-back sale is absent. An asynchronous query recovers `Café` from the committed sale. Removing the required constraint on its name then invalidates the table contract.

## PostgreSQL transactions and recovery {#postgres}

Use a disposable database where your user can create temporary tables. Set `VELA_TEST_POSTGRES` to its connection string through your secret manager. Execute at the repository root.

~~~sh
vela test examples/integration/postgres-transactions.vela
~~~

<<< @/../examples/integration/postgres-transactions.vela

The same label is inserted twice. The first read after rollback is empty. The second insert is committed and its value is readable. The check also covers asynchronous rows and detects a changed nullability constraint.

### Replay a migration after promotion {#replay}

Use PowerShell 7 and PostgreSQL 17 server tools. The script builds an isolated primary and standby in temporary directories. It waits for the receipt to replicate, stops its primary and promotes its replica. Run the script as a unit. The sample below includes a rollback that drops a table.

~~~powershell
dotnet build Vela.slnx -c Release
./eng/tests/postgres-recovery.ps1 -PgBin 'C:\Program Files\PostgreSQL\17\bin'
~~~

<<< @/../examples/integration/postgres-recovery.vela

Look for `PostgreSQL migration committed` and `PostgreSQL recovery verified`. Each operation has a stable key. Replaying the install after rollback returns the recorded result without recreating the table. This depends on durable replication and a single writable primary. See [the recovery limits](../overview/next#recovery).
