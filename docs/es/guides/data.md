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

### Lotes y recorrido por filas {#batches}

`db.execute_batch(database, "insert into items(name) values ($1)", [["A"], ["B"]])` enlaza una lista de textos por ejecución y devuelve el total de filas afectadas. Todas las filas deben tener el mismo número de valores. La llamada abre su propia transacción, revierte el lote si falla y rechaza una transacción ya activa.

`db.each_row(database, sql, parameters, visit)` entrega un objeto JSON por vez como texto. Devuelve `false` desde `visit` para detener el recorrido. El recuento incluye la última fila visitada. Cierra la conexión después de que termine el recorrido.

Cada conexión puede reutilizar hasta 16 sentencias inactivas para consultas `SELECT` cortas de una sola sentencia con parámetros de tamaño fijo. Cada uso enlaza valores nuevos. Se descartan las lecturas fallidas y las sentencias con valores de texto o binarios. Cerrar la conexión o ejecutar migraciones vacía la caché.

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

### Cifrar la conexión {#postgres-tls}

La conexión con otro equipo va cifrada, y Vela comprueba el certificado y el nombre del servidor antes de enviar el usuario y la contraseña. Tu cadena no necesita nada más:

```text
Host=db.example.com;Database=store;Username=app;Password=…
```

Si el servidor no ofrece TLS o su certificado no es válido, `db.open` falla con `kind` igual a `unavailable`. Elige según el servidor:

| Servidor | Qué escribir en la cadena |
| --- | --- |
| Su certificado lo firmó una entidad propia o la de tu proveedor de nube | `Root Certificate=/ruta/ca.pem` |
| Te conectas por IP, y el certificado solo tiene el nombre | El nombre en `Host` |
| No ofrece TLS y está en una red privada, como un contenedor de Docker | `SSL Mode=Disable` |
| `localhost`, `127.0.0.1`, `::1` o un socket de Unix | Nada. No se exige certificado. |

Si escribes `SSL Mode`, Vela usa ese modo. `Prefer` y `Require` no comprueban el certificado. El cifrado de Kerberos no comprueba un certificado, así que con otro equipo Vela solo lo usa si escribes `GSS Encryption Mode` o `SSL Mode`. Hasta la 0.14, una cadena sin `SSL Mode` usaba `Prefer`. Consulta los [modos de cifrado de Npgsql](https://www.npgsql.org/doc/security.html).

Ambos adaptadores devuelven los resultados de consultas convencionales como texto JSON.

`db.query_one<T>` comprueba la conversión a un registro en ejecución y devuelve `None` cuando no hay filas. `db.begin`, `db.commit` y `db.rollback` operan sobre la conexión. Consulta las [pruebas de transacciones con ambos motores](/es/overview/support#transactions).

## Columnas que pueden ser nulas {#null}

Un campo opcional de un registro, como `email: Text?`, es una columna que puede ser `NULL`. Funciona en SQLite, PostgreSQL y DuckDB desde Vela 0.9.0.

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

- `create_table<T>` escribe `NOT NULL` en cada campo que no es opcional. `matches_table<T>` y las funciones comprobadas lo comparan con la tabla.
- Una consulta comprobada no puede leer una columna que puede ser `NULL` en un campo que no es opcional. El compilador informa `VEL3047`.
- Una comparación con `NULL` nunca es verdadera en SQL. Una consulta comprobada acepta `IS NULL` e `IS NOT NULL`, y el valor de una comparación no puede ser opcional.
- En una consulta sin comprobar, un `NULL` para un campo que no es opcional lanza `VelaIoException`.
- `@max_length` y `@required` solo cuentan cuando hay un valor.
