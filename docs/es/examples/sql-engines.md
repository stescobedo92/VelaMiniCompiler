---
title: "SQL en tres motores de bases de datos"
description: "Compara parámetros, resultados tipados, cambios de esquema y reversión con SQLite, DuckDB y PostgreSQL."
---

# SQL en tres motores de bases de datos

Empieza en la [raíz del repositorio 0.11.0](./#setup). Estos ejemplos de SQLite y DuckDB usan bases de datos en memoria. PostgreSQL requiere un entorno de prueba aislado.

| Objetivo | Punto de partida | Qué verificar |
| --- | --- | --- |
| Guardar datos de una aplicación | [SQLite](#sqlite) | Valores enlazados, lecturas tipadas y migraciones reversibles |
| Analizar un lote | [DuckDB](#duckdb) | Resultados ordenados para 4105 filas |
| Coordinar escrituras | [PostgreSQL](#postgres) | Confirmación, reversión y recuperación tras una promoción |

## SQLite desde una fila hasta una migración {#sqlite}

~~~sh
vela run examples/db-sqlite.vela
~~~

<<< @/../examples/db-sqlite.vela

La consulta devuelve `[{"id":1,"body":"hello vela"}]`. A continuación, ejecuta las [pruebas de cesta y productos](./data-formats#json) con los siguientes archivos SQL. Conserva cada par en `examples/integration/migrations`.

::: code-group

<<< @/../examples/integration/migrations/001_catalog.sql [001_catalog.sql]

<<< @/../examples/integration/migrations/001_catalog.down.sql [001_catalog.down.sql]

:::

~~~sh
cd examples/integration
vela run typed-data.vela
vela test checked-sql.vela
~~~

Espera `typed data OK` y dos pruebas aprobadas. El primer programa aplica una migración, la revierte, comprueba que ya no hay nada que revertir y vuelve a aplicarla. También verifica que un nombre con apóstrofo se conserve en una inserción parametrizada.

### Detectar una discrepancia de esquema {#drift}

<<< @/../examples/integration/checked-sql.vela

Ejecuta las pruebas por separado para distinguir los errores de consulta de los cambios en la base de datos.

~~~sh
vela test checked-sql.vela --filter verify_queries
vela test checked-sql.vela --filter detects_drift_before_writes
~~~

- `verify_queries` crea registros tipados, selecciona un intervalo, une equipos con incidencias, cuenta y pagina filas, y elimina dos incidencias. El [subconjunto SQL admitido](../overview/next#data) determina qué sentencias literales se pueden comprobar.
- `detects_drift_before_writes` comienza con un ID de texto donde `Team` espera un entero. La escritura produce `VelaIoException` y la tabla queda vacía. Tras crear la tabla correcta, añadir una columna dentro de una transacción hace que `matches_table` dé falso. Al revertir, el esquema vuelve a coincidir.

Para un CRUD persistente, usa el [repositorio y la migración de tareas](../overview/tareas#migracion-y-acceso-a-datos).

## DuckDB y análisis tipado {#duckdb}

Ejecuta desde `examples/integration`. El último comando vuelve a la raíz del repositorio.

~~~sh
vela test analytics.vela
vela run analytics.vela
cd ../..
~~~

<<< @/../examples/integration/analytics.vela

Busca `DuckDB OK`. La prueba comprueba la fila de índice `4096`, recupera el decimal `-123` y compara un UUID, una fecha y una carga binaria. La venta revertida está ausente. Una consulta asíncrona obtiene `Café` de la venta confirmada. Al quitar la restricción de obligatoriedad del nombre, el esquema deja de cumplir el contrato.

## Transacciones y recuperación en PostgreSQL {#postgres}

Usa una base desechable donde tu usuario pueda crear tablas temporales. Configura `VELA_TEST_POSTGRES` con la cadena de conexión mediante tu gestor de secretos. Ejecuta desde la raíz del repositorio.

~~~sh
vela test examples/integration/postgres-transactions.vela
~~~

<<< @/../examples/integration/postgres-transactions.vela

Se inserta dos veces la misma etiqueta. La primera lectura tras revertir queda vacía. La segunda inserción se confirma y el valor se puede recuperar. La prueba también cubre consultas asíncronas y detecta un cambio en la restricción de nulabilidad.

### Reintentar una migración después de una promoción {#replay}

Usa PowerShell 7 y las herramientas de servidor de PostgreSQL 17. El script crea un primario y una réplica aislados en directorios temporales. Espera a que se replique el comprobante, detiene su primario y promueve su réplica. Ejecuta el script completo. El ejemplo incluye una reversión que elimina una tabla.

~~~powershell
dotnet build Vela.slnx -c Release
./eng/tests/postgres-recovery.ps1 -PgBin 'C:\Program Files\PostgreSQL\17\bin'
~~~

<<< @/../examples/integration/postgres-recovery.vela

Busca `PostgreSQL migration committed` y `PostgreSQL recovery verified`. Cada operación tiene una clave estable. Repetir la instalación tras revertir devuelve el resultado registrado sin recrear la tabla. Esto depende de una replicación duradera y un único primario con escritura. Consulta los [límites de recuperación](../overview/next#recovery).
