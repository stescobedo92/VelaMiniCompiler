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

Both adapters return query results as JSON text for a simple AOT-friendly surface.
