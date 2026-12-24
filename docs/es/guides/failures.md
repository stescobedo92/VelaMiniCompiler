---
title: "Controlar los fallos"
description: "Captura el fallo de un archivo, una base de datos, la red o un assert, lee su clase y conoce cómo termina un programa cuando nadie lo captura."
---

# Controlar los fallos

Un fallo que un programa puede esperar es una excepción de Vela: un archivo que falta, una fila que la base de datos rechaza, un servidor que no responde. Todas derivan de `VelaRuntimeException`. Su mensaje dice qué ocurrió y la línea de tu programa.

## Capturar un fallo {#catch}

Este programa añade dos veces el mismo cliente, lee un archivo que falta y pregunta a un servidor que ya se detuvo.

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

El mensaje contiene la ruta que usó el compilador. Arriba aparece abreviada.

Escribe el manejador específico antes del general. El compilador rechaza el orden contrario. Todos los fallos tienen estos miembros:

| Miembro | Valor |
| --- | --- |
| `message` | Qué ocurrió, con la ubicación al final |
| `source_location` | La línea de tu programa como `archivo:línea:columna` |

## Qué fallo produce cada módulo {#types}

| Fallo | Lo produce |
| --- | --- |
| `VelaDatabaseException` | `vela.core.sqlite`, `vela.core.postgres` y `vela.core.duckdb`, con cada error del motor |
| `VelaNetworkException` | `vela.core.http`, `vela.core.graphql`, `vela.core.grpc` y `vela.core.tcp`: un puerto ocupado, una conexión rechazada, un tiempo agotado o un error en la configuración de un servidor |
| `VelaIoException` | `vela.core.io` y `vela.core.stream`, un `Secret` que falta y el cifrado en un sistema que no lo tiene. También una consulta tipada cuyas columnas no coinciden con el registro, un método de NuGet y una biblioteca nativa |
| `VelaFormatException` | Texto que no se puede leer o escribir como JSON, hexadecimal, Base64 o UTF-8, una clave que no es válida, una zona horaria o un día que no existe, y un argumento fuera de su intervalo |
| `VelaAssertionException` | Un `assert` que no se cumple |
| `VelaProcessException` | `vela.core.system` |
| `VelaConcurrencyException` | `vela.concurrent` y los canales: un bloqueo liberado dos veces o un valor enviado a un canal cerrado. También una lista que cambia mientras uno de sus métodos la lee, y un [bucle paralelo](./parallel#same-object) que cambia dos veces un objeto |
| `VelaCancellationException` | Cualquier operación que se detiene porque el programa la canceló |
| `VelaDependencyInjectionException` | `vela.core.di`: un servicio sin registrar, un ciclo o un proveedor cerrado |
| `VelaIndexOutOfRangeException`, `VelaKeyNotFoundException`, `VelaNullReferenceException` | Un índice, una clave o un valor opcional que no existe |
| `VelaOverflowException`, `VelaArithmeticException`, `VelaInvalidCastException` | La aritmética comprobada y las conversiones, también con fechas e instantes |
| `VelaCleanupException` | Varios fallos, cuando un `defer` falla mientras otro fallo está en camino |

Algunas funciones devuelven el fallo como un valor y no lo lanzan. Una llamada de un cliente gRPC tipado devuelve `Result<T, GrpcError>`, y [`json.read`](./json) devuelve `Result<T, Text>` con el motivo. `json.deserialize`, `yaml.deserialize`, `time.parse`, `crypto.decrypt`, `io.child` y las funciones `try_` devuelven un `Option`.

El constructor de un servicio también puede fallar. En ese caso `di.get_required` lanza el fallo del constructor, de modo que un manejador de `VelaDatabaseException` sigue funcionando.

## Fallos de una base de datos {#database}

`VelaDatabaseException` tiene dos miembros más. `kind` es igual en los tres motores, así que el programa no depende de uno de ellos. `code` es el código del motor como texto, para los casos que `kind` no cubre.

| `kind` | Significado | `code` en SQLite | `code` en PostgreSQL |
| --- | --- | --- | --- |
| `unique` | Ya existe una fila con esta clave | `2067`, `1555` | `23505` |
| `foreign_key` | La fila apunta a otra que no existe, o hay filas que apuntan a ella | `787` | `23503` |
| `not_null` | Una columna obligatoria no tiene valor | `1299` | `23502` |
| `check` | Una regla `check` de la tabla rechaza la fila | `275` | `23514` |
| `busy` | Otra conexión retiene la base de datos o la fila. Inténtalo de nuevo | `5`, `6` | `40001`, `40P01`, `55P03` |
| `unavailable` | La base de datos no se puede abrir o alcanzar, o el programa la cerró | `14`, `26` | `28P01`, `3D000`, `57P03`, o vacío cuando el servidor no responde |
| `syntax` | El SQL no es válido, o nombra una tabla o una columna que no existe | `1` | `42601`, `42P01` |
| `other` | Cualquier otro caso. Lee `code` y `message` | | |

DuckDB no tiene números. Su `code` es el nombre del error, como `Constraint` o `Catalog`.

## Cuando nadie lo captura {#uncaught}

El programa escribe una línea en la salida de errores y termina con el código 1. Ocurre lo mismo con `vela run`, con un programa creado por `vela build` y con un main `async`.

```text
error: SQLite Error 19: 'UNIQUE constraint failed: customers.email'. (app.vela:9:5)
```

Las acciones de `defer` y los bloques `finally` se ejecutan antes de que termine el programa. Asigna `1` a `VELA_BACKTRACE` para añadir la traza de .NET:

```powershell
$env:VELA_BACKTRACE = "1"
vela run app.vela
```

- Una prueba que falla muestra su mensaje y las demás continúan. Consulta [Pruebas](./testing).
- Con un depurador conectado, el programa se detiene donde ocurre el fallo.
- Una función de una biblioteca compartida devuelve un estado cuando su resultado es texto, una lista, una opción, un `Decimal` o `Void`. Cualquier otra función termina el proceso, así que captura el fallo dentro de ella. Consulta [Interoperabilidad nativa](./native-interop#failures).
- Un manejador de HTTP que falla responde 500 y el servidor continúa.
