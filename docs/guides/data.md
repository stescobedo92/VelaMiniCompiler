---
title: Databases
description: SQLite and PostgreSQL adapters for Vela programs.
---

# Databases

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

```vela
include vela.core.postgres as db;

fn main() -> Void {
    let database = db.open("Host=localhost;Username=vela;Password=vela;Database=vela");
    defer db.close(database);
    db.migrate(database, "migrations");
}
```

Both adapters return query results as JSON text for a simple AOT-friendly surface.
