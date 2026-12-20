---
title: SQLite notes (parameterized)
description: Store and query notes with bound $1 parameters so input can never become SQL.
---

# SQLite notes (parameterized)

Try [commit and rollback on SQLite and PostgreSQL](/overview/support#transactions) with the development compiler.

An in-memory notes table written the safe way: every user value travels as a
bound parameter, never as interpolated SQL text. Based on
`examples/db-sqlite.vela`.

```vela
include vela.core;
include vela.core.sqlite as db;

fn main() -> Void {
    let database = db.open(":memory:");
    defer db.close(database);
    db.execute(database, "create table notes(id integer primary key, body text not null);");
    db.execute_params(database, "insert into notes(body) values ($1);", ["hello vela"]);
    db.execute_params(database, "insert into notes(body) values ($1);", ["x'); drop table notes;--"]);
    let rows = db.query_params(database, "select body from notes where body = $1;", ["x'); drop table notes;--"]);
    print(rows);
    print(db.query(database, "select count(*) as n from notes;"));
}
```

```powershell
vela run sqlite-notes.vela
```

Output:

```text
[{"body":"x'); drop table notes;--"}]
[{"n":2}]
```

The classic injection payload is stored and found again **as data**, and the
table is still there with both rows. `execute_params`/`query_params` bind
the `List<Text>` values to `$1…$n` through Microsoft.Data.Sqlite (and the
same shape works on PostgreSQL via `vela.core.postgres`), while plain
`execute` stays available for fixed DDL like the `create table` above.

Next: [a REST API with an authorized route](/examples/rest-api).
