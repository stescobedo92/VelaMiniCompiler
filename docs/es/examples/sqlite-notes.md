---
title: "Notas en SQLite con parámetros"
description: "Vincula valores de entrada a una consulta en una base en memoria."
---

# Notas en SQLite con parámetros

Este ejemplo se basa en `examples/db-sqlite.vela`. Cada dato proporcionado por el usuario se vincula a un parámetro de la consulta.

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

La salida muestra las filas recuperadas.

```text
[{"body":"x'); drop table notes;--"}]
[{"n":2}]
```

La entrada que parece código SQL se guarda y se recupera **como texto**. La tabla conserva las dos filas. `execute_params` y `query_params` enlazan `List<Text>` con `$1…$n` mediante Microsoft.Data.Sqlite. PostgreSQL admite la misma interfaz en `vela.core.postgres`. Para DDL fijo como `CREATE TABLE` puedes usar `execute`.

Consulta también las [transacciones verificadas](/es/overview/support#transactions).

Siguiente paso · [API REST con autorización](/es/examples/rest-api).
