---
title: Databases
description: SQLite and PostgreSQL adapters for Vela programs.
---

# Databases

See [changes after 0.6.0](/overview/next#data) to test the local compiler. The examples on that page require a build from this checkout.

For the compiler on `master`, see the [development examples and their limits](/overview/development#data).

The development compiler adds `db.query_one<T>` for a single typed row and `begin`, `commit` and `rollback` for transactions. [Run the SQLite and PostgreSQL examples](/overview/support#transactions).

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

Both adapters return query results as JSON text for a simple AOT-friendly surface.
