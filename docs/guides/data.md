---
title: Databases
description: SQLite and PostgreSQL adapters for Vela programs.
---

# Databases

[Compare SQLite, PostgreSQL and DuckDB with complete programs](../examples/sql-engines).

Vela supports `db.query_one<T>` for a single typed row and `begin`, `commit` and `rollback` for transactions. [Run the SQLite and PostgreSQL examples](/overview/support#transactions).

Vela exposes databases as opt-in core modules with isolated runtimes.

## SQLite

```vela
include vela.core.sqlite as db;

fn main() -> Void {
    let database = db.open("app.db");
    defer db.close(database);
    db.migrate(database, "migrations");
    db.execute_params(database, "insert into items(name) values ($1);", ["vela"]);
    print(db.query_params(database, "select * from items where name = $1;", ["vela"]));
}
```

`db.migrate` applies `*.sql` files in sorted file-name order and records them in `_vela_migrations`.

::: tip Prefer bound parameters
`execute_params` and `query_params` bind each `List<Text>` value to the
`$1…$n` placeholders through the database driver, so untrusted input is data,
never SQL text. Keep plain `execute`/`query` for fixed DDL and migrations,
and see the [SQLite notes example](/examples/sqlite-notes) for an injection
payload that round-trips as a stored string.
:::

### Batches and row callbacks {#batches}

`db.execute_batch(database, "insert into items(name) values ($1)", [["A"], ["B"]])` binds one list of texts per execution and returns the total number of affected rows. Every row must have the same number of values. The call owns its transaction, rolls back the batch on failure and rejects an already active transaction.

`db.each_row(database, sql, parameters, visit)` passes one JSON object at a time as text. Return `false` to stop. The returned count includes the last row visited. Close the connection after the callback finishes.

Each connection can reuse up to 16 idle statements for short single `SELECT` queries with fixed-size bindings. The next use binds fresh values. Reads that fail and commands with text or blob values are discarded. Closing the connection or running migrations clears the cache.

### One connection for each request {#pooling}

`db.close` closes the file, so another program can move or delete it. Opening a file again costs about 0.4 ms. A program that opens the database for every request can add `Pooling=True` to the connection string, for example `db.open("Data Source=app.db;Pooling=True")`. The file then stays open after `db.close`, until the program ends.

## Failures {#failures}

Every error of SQLite, PostgreSQL and DuckDB raises `VelaDatabaseException`. Its `kind` is the same for the three engines, and `code` is the code of the engine.

```vela
try {
    db.execute_params(database, "insert into items(name) values ($1);", [name]);
}
catch VelaDatabaseException error {
    if error.kind == "unique" {
        print("This name already exists.");
    }
    else {
        print($"{error.kind} {error.code}: {error.message}");
    }
}
```

See the [table of kinds](./failures#database).

## PostgreSQL

Use a test database and set the `VELA_TEST_POSTGRES` environment variable to its connection string. This example applies the files in `migrations/` to that database.

```vela
include vela.core.env;
include vela.core.postgres as db;

fn main() -> Void {
    let connection = env.get_or("VELA_TEST_POSTGRES", "");
    assert connection != "", "Set VELA_TEST_POSTGRES.";
    let database = db.open(connection);
    defer db.close(database);
    db.migrate(database, "migrations");
}
```

### Encrypt the connection {#postgres-tls}

A connection to another computer is encrypted, and Vela checks the certificate and the name of the server before it sends the user and the password. Your connection string needs nothing else:

```text
Host=db.example.com;Database=store;Username=app;Password=…
```

If the server does not offer TLS or its certificate is not valid, `db.open` fails with the `kind` `unavailable`. Choose by server:

| Server | What to write in the connection string |
| --- | --- |
| Your own authority, or the one of your cloud provider, signed its certificate | `Root Certificate=/path/ca.pem` |
| You connect by IP address, and the certificate has only the name | The name in `Host` |
| It does not offer TLS and is in a private network, such as a Docker container | `SSL Mode=Disable` |
| `localhost`, `127.0.0.1`, `::1` or a Unix socket | Nothing. No certificate is required. |

If you write `SSL Mode`, Vela uses that mode. `Prefer` and `Require` do not check the certificate. Kerberos encryption does not check a certificate, so with another computer Vela uses it only if you write `GSS Encryption Mode` or `SSL Mode`. Until 0.14, a connection string without `SSL Mode` used `Prefer`. See the [encryption modes of Npgsql](https://www.npgsql.org/doc/security.html).

Both adapters return query results as JSON text for a simple AOT-friendly surface.

## Columns that can be null {#null}

An optional field of a record, such as `email: Text?`, is a column that can be `NULL`. It works in SQLite, PostgreSQL and DuckDB since Vela 0.9.0.

```vela
include vela.core.sqlite as db;

@table("person")
record Person {
    id: Int;
    name: Text;
    email: Text?;
}

record NewEmail {
    email: Text?;
    id: Int;
}

fn main() -> Void {
    let conn = db.open(":memory:");
    defer db.close(conn);
    db.create_table<Person>(conn);
    db.execute_checked(conn, "INSERT INTO person (id, name, email) VALUES ($1, $2, $3)", Person(1, "Ana", none<Text>()));
    let missing = db.query_checked<Person>(conn, "SELECT id, name, email FROM person WHERE email IS NULL");
    print($"{missing[0].name}: {missing[0].email.value_or("no email")}");
    db.execute_checked(conn, "UPDATE person SET email = $1 WHERE id = $2", NewEmail(some<Text>("ana@example.com"), 1));
}
```

- `create_table<T>` writes `NOT NULL` for every field that is not optional. `matches_table<T>` and the checked functions compare it with the table.
- A checked query cannot read a column that can be `NULL` into a field that is not optional. The compiler reports `VEL3047`.
- A comparison with `NULL` is never true in SQL. A checked query accepts `IS NULL` and `IS NOT NULL`, and the value of a comparison cannot be optional.
- In a query that is not checked, a `NULL` for a field that is not optional raises `VelaIoException`.
- `@max_length` and `@required` count only when there is a value.
