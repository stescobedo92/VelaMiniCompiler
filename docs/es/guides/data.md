---
title: "Bases de datos"
description: "Usa SQLite o PostgreSQL, vincula parámetros y prueba las transacciones."
---

# Bases de datos

[Compara SQLite, PostgreSQL y DuckDB con programas completos](../examples/sql-engines).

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

### Una conexión por petición {#pooling}

`db.close` cierra el archivo, de modo que otro programa puede moverlo o borrarlo. Volver a abrirlo cuesta unos 0,4 ms. Un programa que abre la base de datos en cada petición puede añadir `Pooling=True` a la cadena de conexión, por ejemplo `db.open("Data Source=app.db;Pooling=True")`. En ese caso el archivo queda abierto después de `db.close`, hasta que termina el programa.

## Fallos {#failures}

Todo error de SQLite, PostgreSQL y DuckDB lanza `VelaDatabaseException`. Su `kind` es igual en los tres motores y `code` es el código del motor.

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

Consulta la [tabla de clases](./failures#database).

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

`db.query_one<T>` comprueba la conversión a un registro en ejecución y devuelve `None` cuando no hay filas. `db.begin`, `db.commit` y `db.rollback` operan sobre la conexión. Consulta las [pruebas de transacciones con ambos motores](/es/overview/support#transactions).
