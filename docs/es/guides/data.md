---
title: "Bases de datos"
description: "Usa SQLite o PostgreSQL, vincula parámetros y prueba las transacciones."
---

# Bases de datos

Consulta los [cambios posteriores a 0.6.0](/es/overview/next#data) para probar el compilador local. Los ejemplos de esa página requieren compilar este repositorio.

Para el compilador de la rama `master`, consulta los [ejemplos de desarrollo y sus límites](/es/overview/development#data).

Cada base de datos se activa mediante un módulo opcional con su propio adaptador.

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

`db.migrate` aplica archivos `*.sql` en orden de nombre y registra los aplicados en `_vela_migrations`.

::: tip Vincula los parámetros
`execute_params` y `query_params` enlazan cada valor de `List<Text>` con un marcador `$1…$n` a través del controlador. Reserva `execute` y `query` para SQL fijo y migraciones. En el ejemplo de [notas con SQLite](/es/examples/sqlite-notes) una cadena que parece SQL se conserva como dato.
:::

## PostgreSQL

Usa una base de pruebas y define la variable de entorno `VELA_TEST_POSTGRES` con la cadena de conexión. La migración aplica los archivos de `migrations/` a esa base.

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

Ambos adaptadores devuelven los resultados de consultas convencionales como texto JSON.

En la rama de desarrollo, `db.query_one<T>` comprueba la conversión a un registro en ejecución y devuelve `None` cuando no hay filas. `db.begin`, `db.commit` y `db.rollback` operan sobre la conexión. Consulta las [pruebas de transacciones con ambos motores](/es/overview/support#transactions).
