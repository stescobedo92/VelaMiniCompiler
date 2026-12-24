---
title: Handle failures
description: Catch the failure of a file, a database, the network or an assert, read its kind, and learn how a program ends when nobody catches it.
---

# Handle failures

A failure that a program can expect is a Vela exception: a file that is missing, a row that the database rejects, a server that does not answer. Every one of them derives from `VelaRuntimeException`. Its message says what happened and the line of your program.

## Catch a failure {#catch}

This program adds the same customer twice, reads a file that is missing and asks a server that already stopped.

```powershell
vela run examples/runtime-failures.vela
```

<<< @/../examples/runtime-failures.vela{vela}

```text
ana@example.com: added
ana@example.com: already there
ana: not an address
default settings
email
ana@example.com
the server does not answer
the table has customers (runtime-failures.vela:72:9)
done
```

The message contains the path that the compiler used. It is shortened above.

Write the specific handler before the general one. The compiler rejects the opposite order. Every failure has these members:

| Member | Value |
| --- | --- |
| `message` | What happened, with the source location at the end |
| `source_location` | The line of your program as `file:line:column` |

## Which failure each module raises {#types}

| Failure | Raised by |
| --- | --- |
| `VelaDatabaseException` | `vela.core.sqlite`, `vela.core.postgres` and `vela.core.duckdb`, for every error of the engine |
| `VelaNetworkException` | `vela.core.http`, `vela.core.graphql`, `vela.core.grpc` and `vela.core.tcp`: a busy port, a refused connection, a timeout, or a mistake in the configuration of a server |
| `VelaIoException` | `vela.core.io` and `vela.core.stream`, a missing `Secret`, and encryption on a system that does not have it. Also a typed query whose columns do not match the record, a NuGet method and a native library |
| `VelaFormatException` | Text that cannot be read or written as JSON, hexadecimal, Base64 or UTF-8, a key that is not valid, a time zone or a day that does not exist, and an argument outside its range |
| `VelaAssertionException` | A failed `assert` |
| `VelaProcessException` | `vela.core.system` |
| `VelaConcurrencyException` | `vela.concurrent` and channels: a lock released twice, or a value sent to a closed channel. Also a list that changes while one of its methods reads it, and a [parallel loop](./parallel#same-object) that changes one object twice |
| `VelaCancellationException` | Any operation that stops because the program cancelled it |
| `VelaDependencyInjectionException` | `vela.core.di`: a service that is not registered, a cycle, or a closed provider |
| `VelaIndexOutOfRangeException`, `VelaKeyNotFoundException`, `VelaNullReferenceException` | An index, a key or an optional value that is not there |
| `VelaOverflowException`, `VelaArithmeticException`, `VelaInvalidCastException` | Checked arithmetic and conversions, also with dates and instants |
| `VelaCleanupException` | Several failures, when a `defer` fails while another failure is on its way |

Some functions return the failure as a value, and do not raise it. A call of a typed gRPC client returns `Result<T, GrpcError>`, and [`json.read`](./json) returns `Result<T, Text>` with the reason. `json.deserialize`, `yaml.deserialize`, `time.parse`, `crypto.decrypt`, `io.child` and the `try_` functions return an `Option`.

The constructor of a service can fail too. `di.get_required` then raises the failure of the constructor, so a handler for `VelaDatabaseException` still works.

## Failures of a database {#database}

`VelaDatabaseException` has two more members. `kind` is the same for the three engines, so the program does not depend on one of them. `code` is the code of the engine as text, for the cases that `kind` does not cover.

| `kind` | Meaning | `code` in SQLite | `code` in PostgreSQL |
| --- | --- | --- | --- |
| `unique` | A row with this key already exists | `2067`, `1555` | `23505` |
| `foreign_key` | The row points to another one that does not exist, or other rows point to it | `787` | `23503` |
| `not_null` | A required column has no value | `1299` | `23502` |
| `check` | A `check` rule of the table rejects the row | `275` | `23514` |
| `busy` | Another connection holds the database or the row. Try again | `5`, `6` | `40001`, `40P01`, `55P03` |
| `unavailable` | The database cannot be opened or reached, or the program closed it | `14`, `26` | `28P01`, `3D000`, `57P03`, or empty when the server does not answer |
| `syntax` | The SQL is not valid, or names a table or a column that does not exist | `1` | `42601`, `42P01` |
| `other` | Anything else. Read `code` and `message` | | |

DuckDB has no numbers. Its `code` is the name of the error, such as `Constraint` or `Catalog`.

## When nobody catches it {#uncaught}

The program writes one line to standard error and ends with the exit code 1. The same happens with `vela run`, with a program that `vela build` created, and with an `async` main.

```text
error: SQLite Error 19: 'UNIQUE constraint failed: customers.email'. (app.vela:9:5)
```

The actions of `defer` and the `finally` blocks run before the program ends. Set `VELA_BACKTRACE` to `1` to add the stack trace of .NET:

```powershell
$env:VELA_BACKTRACE = "1"
vela run app.vela
```

- A failed test shows its message, and the other tests continue. See [Testing](./testing).
- With a debugger attached, the program stops where the failure happens.
- A function of a shared library returns a status when its result is text, a list, an option, a `Decimal` or `Void`. Any other function ends the process, so catch the failure inside it. See [Native interop](./native-interop#failures).
- A handler of HTTP that fails answers 500, and the server continues.
