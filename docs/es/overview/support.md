---
title: Pruebas de extremo a extremo
description: Reproduce los flujos de Vela con el inventario, la API de tareas y una prueba de integración en PostgreSQL.
---

# Pruebas de extremo a extremo

Empieza en la [raíz del repositorio](../examples/#setup) con Vela 0.7.0. Usa `vela` con la CLI instalada o [compila la CLI](./modulos#preparar-la-cli) para definir `$vela` y usar `dotnet $vela`. Cada prueba cubre el caso y el entorno indicados.

| Funcionalidad verificada | Qué puedes reproducir |
| --- | --- |
| ✅ Proyectos multifichero y módulos | [Importar reglas de inventario](./modulos) y reservar cinco unidades de doce. |
| ✅ `public`, `private` e `internal` | [Comprobar accesos permitidos y rechazados](#modules) entre archivos y paquetes. |
| ✅ Workspaces | [Comprobar todos los miembros y ejecutar sus pruebas](#cli) con un manifiesto de workspace compartido. |
| ✅ HTTP con parámetros y códigos de estado | [Crear, listar, actualizar y eliminar tareas](./tareas). Comprobar `Location`, `201`, `204`, `400` y `404`. |
| ✅ Serialización JSON tipada | [Leer y validar registros](./tareas#contratos-de-entrada-y-salida). Rechazar campos ausentes, duplicados o desconocidos. |
| ✅ Swagger con esquemas y parámetros | [Ejecutar una petición](#swagger) con parámetros de ruta o consulta y leer la respuesta con sangría. |
| ✅ Transacciones SQLite y PostgreSQL | [Revertir una inserción y confirmar otra](#transactions) en ambos motores. |
| ✅ `doctor`, `publish` y `test --watch` | [Comprobar el SDK, ejecutar un binario nativo y repetir pruebas al guardar](#cli). |
| ✅ Instalación global actualizada | [Localizar la CLI fuera del repositorio](#global) y verificar el runtime y sus adaptadores. |
| ✅ Miembros y editor | [Métodos privados y renombrado entre archivos](./development#projects). |
| ✅ Controladores HTTP | [Ruta, filtro, salud y pruebas de transporte](./development#web). |
| ✅ JSON y SQL | [Registros anidados, varias filas, parámetros y migración inversa](./development#data). |
| ✅ Tipos y bibliotecas | [Fechas, UUID, bytes, SIMD, XML, regex](./development#language), [YAML y DuckDB](./development#data) y [NuGet](./development#nuget). |
| ✅ Destinos probados | [HTTP y SQLite con Native AOT](./development#aot) y [seis tipos escalares con C, C++, WebAssembly y WASI](./release-06#portable). |
| ✅ Validación de datos | [Recuperar datos anidados](../examples/data-formats) y [detectar cambios de esquema](../examples/sql-engines#drift) antes de escribir. |
| ✅ Transporte HTTP | [Probar autenticación, CORS, límites de peticiones, TLS y WebSockets](../examples/http-pipeline#transport). |
| ✅ Bibliotecas y destinos portables | [Ejecutar los clientes C/C++, Wasm y WASI](../examples/native-targets). |
| ✅ Aplicaciones | [Observar el mismo cambio de estado](./platforms#app) en Windows, navegador y emulador Android. |
| 🧪 Destinos experimentales | [Arrancar el invitado y verificar el filtro](./platforms#verify) en simuladores. |

## Verificar la instalación global {#global}

Después de la [instalación](/es/getting-started/install), abre una ventana nueva de PowerShell fuera del repositorio. Revisa la ruta para identificar qué instalación vas a usar.

~~~powershell
(Get-Command vela.exe).Source
vela.exe doctor
~~~

En la instalación de desarrollo de Windows, `vela.exe` está en `%LOCALAPPDATA%\Vela\bin`. El diagnóstico muestra el SDK, el catálogo firmado, el runtime y los adaptadores de HTTP, interfaz gráfica, gRPC, SQLite, PostgreSQL, DuckDB y YAML. En los pasos siguientes, `dotnet $vela` selecciona la compilación que acabas de preparar.

## Comprobar el acceso entre módulos {#modules}

En una copia de [stock](./modulos), abre `src/inventory/rules.vela` y su consumidor en `src/main.vela`.

<<< @/../examples/packages/stock/src/inventory/rules.vela

1. Ejecuta `dotnet $vela run examples/packages/stock`. La llamada pública imprime `7`.
2. Cambia `public fn reserve` por `internal fn reserve`. El consumidor pertenece al mismo paquete y sigue imprimiendo `7`. Una llamada desde otro paquete produce `VEL3043`.
3. Restaura la declaración pública. Sustituye el bloque `match` del consumidor por `print(stock.valid(5));`. La comprobación del paquete informa de `VEL3043` porque `valid` es privada del archivo de reglas. Restaura el consumidor antes de continuar.

Las [pruebas del compilador](https://github.com/stescobedo92/VelaMiniCompiler/blob/master/tests/Vela.Backend.Tests/ProjectTests.cs) comprueban la ubicación del diagnóstico en ambos rechazos, los ciclos y la resolución de nombres.

## Probar el workspace y publicar la CLI {#cli}

~~~powershell
dotnet $vela doctor
dotnet $vela workspace check examples/packages
dotnet $vela workspace test examples/packages
dotnet $vela test examples/packages/stock --watch
~~~

Todos los miembros deben terminar sin fallos. El inventario ejecuta dos pruebas y la API ejecuta tres. Guarda un cambio en `examples/packages/stock/tests/reservations.vela` para repetir las pruebas del inventario. Pulsa `Ctrl+C` para salir. En Windows x64, con los [requisitos de Native AOT](/es/guides/targets), publica y ejecuta la CLI.

~~~powershell
dotnet $vela publish examples/packages/stock --target win-x64
& .\examples\packages\stock\target\win-x64\release\bin\main.exe
~~~

El ejecutable imprime `7`. Comprueba el modo efectivo de publicación de cada aplicación. La API de tareas usa el framework por defecto. Con `--mode native-aot` puedes [publicar el servidor HTTP nativo](./development#aot).

## Leer una respuesta real en Swagger {#swagger}

~~~powershell
Set-Location examples/packages/tasks-api
dotnet $vela test . --coverage
dotnet $vela run .
~~~

Abre [Swagger UI](http://127.0.0.1:8081/swagger) en el mismo equipo. Ejecuta `POST /tareas` con `{"titulo":"Revisar informe"}`. Abre `GET /tareas`, pulsa **Try it out**, escribe `1` en `limite` y pulsa **Execute**. En una base nueva, el panel **Response** muestra el siguiente arreglo.

~~~json
[
  {
    "id": 1,
    "titulo": "Revisar informe",
    "estado": "pendiente"
  }
]
~~~

La interfaz aplica dos espacios de sangría a los objetos y arreglos JSON. Conserva los enteros grandes, la precisión decimal y el cuerpo HTTP original. El texto plano se muestra tal como llegó. Usa el `id` recibido en `GET /tareas/{id}`. Comprueba el parámetro entero, el esquema de arreglo y los códigos de éxito en el [documento OpenAPI](http://127.0.0.1:8081/swagger/v1/swagger.json). El [tutorial de tareas](./tareas) incluye la inyección de dependencias, el repositorio, las migraciones, los casos de error y la prueba CRUD completa.

## Probar los dos motores de datos {#transactions}

**SQLite** se prueba al ejecutar `dotnet $vela test examples/packages/tasks-api` desde la raíz del repositorio. La [prueba de transacciones](./tareas#pruebas-ejecutables) usa una conexión en memoria.

**PostgreSQL** requiere una base de pruebas con permisos para crear tablas temporales. Proporciona la cadena de conexión en la variable de entorno `VELA_TEST_POSTGRES` desde tu gestor de secretos local. Evita guardar el valor en el repositorio o en los registros. Ejecuta el comando desde la raíz del repositorio.

~~~powershell
dotnet $vela test examples/integration/postgres-transactions.vela
~~~

<<< @/../examples/integration/postgres-transactions.vela

La prueba con PostgreSQL 17.12 envía un valor con apóstrofo como parámetro, lo lee como registro, comprueba su ausencia tras revertir y recupera la fila confirmada. La tabla temporal desaparece cuando termina la sesión. Esta prueba requiere un servidor real y se ejecuta por separado del workspace.

## Trabajo pendiente {#next}

- 🟡 Ampliar el análisis incremental y los espacios de nombres de tipos. [Ver editor y caché](./development#projects).
- 🟡 Verificar límites con carga sostenida y autorización por recurso. [Probar políticas HTTP](./development#web).
- 🟡 Detectar cambios del esquema real y verificar la conmutación por fallo. [Probar esquemas declarados y reversión](./release-06#sql).

Consulta la [evolución del compilador](./evolucion) y las [pruebas para producción](./produccion) antes de elegir un destino de despliegue.
