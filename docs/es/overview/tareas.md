---
title: Una API REST de tareas completa
description: CRUD con inyección por constructor, DI, SQLite, OpenAPI, Swagger UI y pruebas HTTP en Vela.
lang: es-MX
---

# Una API REST de tareas completa

Este [proyecto ejecutable](https://github.com/stescobedo92/VelaMiniCompiler/tree/v0.11.0/examples/packages/tasks-api) conecta contratos de entrada, un repositorio SQLite y rutas HTTP. Puedes recorrer las cinco operaciones desde Swagger y repetirlas en pruebas con una base aislada.

::: info Vela 0.11.0
Empieza en la [copia de 0.11.0](../examples/#setup). Usa `vela` en lugar de `dotnet $vela` con la distribución instalada o [compila la CLI](./modulos#preparar-la-cli) primero. Ejecuta las pruebas **dentro del directorio del paquete** para que SQLite encuentre `migrations/`.
:::

## Ejecutar en local

~~~powershell
Set-Location examples/packages/tasks-api
dotnet $vela check .
dotnet $vela test . --coverage
dotnet $vela run .
~~~

Abre [Swagger UI](http://127.0.0.1:8081/swagger) o el [contrato OpenAPI](http://127.0.0.1:8081/swagger/v1/swagger.json). Estas direcciones requieren el servidor en tu PC. El proceso escucha en la interfaz de loopback. Para detenerlo usa `Ctrl+C`.

La aplicación aplica las migraciones de `migrations/` en el arranque y guarda los datos en `ejemplo-tareas.db` dentro del directorio de trabajo. Las pruebas usan `:memory:` y un puerto temporal. La validación limita el cuerpo a 8192 bytes y el listado a 100 elementos.

La [aplicación de tareas](../guides/apps#offline) para la web, Android y el escritorio usa esta API. Un navegador necesita permiso para llamarla desde otra dirección. Define `TAREAS_ORIGEN` con la dirección del sitio, como `http://localhost:8096`, antes de arrancar el servidor.

## Probar el ciclo de una tarea

En Swagger, abre `POST /tareas`, pulsa **Try it out** y **Execute**. Copia el `id` de la respuesta. Para las demás operaciones introdúcelo en la casilla de ruta. Para listar, usa el campo opcional `limite`.

| Operación | Entrada | Resultado esperado |
| --- | --- | --- |
| `GET /health` | Sin cuerpo | `200` y `{"ok":true}`. Solo comprueba que el servicio responde. |
| `POST /tareas` | `{"titulo":"Revisar informe"}` | `201`, tarea en estado `pendiente` y cabecera `Location` |
| `GET /tareas?limite=10` | Entero de 1 a 100. Por defecto 20. | `200` y un arreglo ordenado por id descendente |
| `GET /tareas/{id}` | Id entero positivo | `200` con la tarea o `404` |
| `PUT /tareas/{id}` | `{"estado":"completada"}` o `{"estado":"pendiente"}` | `200` con la tarea actualizada o `404` |
| `DELETE /tareas/{id}` | Id entero positivo | `204` sin cuerpo o `404` si ya se eliminó |

También puedes ejecutar este recorrido en una segunda consola de PowerShell 7. Usa la ruta devuelta por el servidor para no depender de que la tabla esté vacía.

~~~powershell
$base = 'http://127.0.0.1:8081'
$alta = Invoke-WebRequest "$base/tareas" -Method Post -ContentType 'application/json' -Body '{"titulo":"Revisar informe"}'
$alta.StatusCode
$alta.Content
$recurso = $base + [string]$alta.Headers.Location[0]
Invoke-RestMethod "$base/tareas?limite=10"
Invoke-RestMethod $recurso
Invoke-RestMethod $recurso -Method Put -ContentType 'application/json' -Body '{"estado":"completada"}'
(Invoke-WebRequest $recurso -Method Delete).StatusCode
(Invoke-WebRequest $recurso -SkipHttpErrorCheck).StatusCode
~~~

En una base nueva, la primera respuesta incluye `Location: /tareas/1` y este cuerpo.

~~~json
{
  "id": 1,
  "titulo": "Revisar informe",
  "estado": "pendiente"
}
~~~

El panel **Response** muestra el JSON real con dos espacios de sangría, incluidos los arreglos de `GET /tareas`. Consulta el [ejemplo de listado](./support#swagger). El cuerpo enviado a los clientes HTTP se conserva intacto.

### Rechazar entradas inválidas

Prueba estos casos sin modificar los datos.

~~~powershell
$opciones = @{ Method = 'Post'; ContentType = 'application/json'; SkipHttpErrorCheck = $true }
foreach ($json in @('{}', '{"titulo":"  "}', '{"titulo":"a","extra":1}', '{"titulo":"a","titulo":"b"}')) {
    $r = Invoke-WebRequest "$base/tareas" @opciones -Body $json
    "$($r.StatusCode) $($r.Content)"
}
(Invoke-WebRequest "$base/tareas?limite=101" -SkipHttpErrorCheck).StatusCode
~~~

Se espera `400`. Para el alta, el cuerpo de error es `{"error":"titulo_invalido"}`. Un cuerpo superior al límite produce `413`. Un tipo de contenido distinto de `application/json` en el alta o cambio de estado produce `415`. Un error inesperado en el manejador devuelve `500` sin incluir detalles internos.

## Cómo está construido

### Contratos de entrada y salida

`json.deserialize<T>` devuelve `Option<T>`. Exige las propiedades del registro y rechaza JSON inválido, valores nulos en campos que no son opcionales, tipos incompatibles, propiedades desconocidas y duplicadas. `@required` rechaza también texto vacío o compuesto solo por espacios. `@max_length(120)` mide unidades UTF-16 antes de recortar espacios. `json.serialize` usa los nombres de campo declarados.

El compilador genera el código que lee y escribe cada registro. La [guía de JSON](../guides/json) tiene todos los tipos y `json.read`, que además da el motivo de un rechazo. El repositorio enlaza parámetros tipados y devuelve `List<Tarea>` desde `db.query_many<Tarea>`. La ruta usa `json.serialize` y declara el mismo tipo en OpenAPI. Consulta el [ejemplo con registros anidados](./development#data).

<<< @/../examples/packages/tasks-api/vela.toml

<<< @/../examples/packages/tasks-api/src/domain/models.vela

### Migración y acceso a datos

El esquema restringe los estados y la longitud del título. `db.query_one<Tarea>` usa parámetros posicionales y exige una fila compatible con el registro. Devuelve `None` si no hay filas y señala un error si hay más de una o si el formato es incompatible. Cada escritura con `RETURNING` obtiene el resultado de la misma sentencia.

<<< @/../examples/packages/tasks-api/migrations/001_tasks.sql

El repositorio recibe una conexión y un mutex. `defer` libera el mutex aunque falle una consulta. El diseño permite una sola operación a la vez en la conexión. Para cargas con mucha concurrencia, mide la espera y evalúa otro modelo de conexión.

<<< @/../examples/packages/tasks-api/src/data/repository.vela

### Inyección de dependencias y arranque

La raíz de composición registra el repositorio por interfaz y activa la validación del proveedor. El programa abre y cierra la conexión. Las pruebas sustituyen la ruta del archivo por una base en memoria.

<<< @/../examples/packages/tasks-api/src/main.vela

### Rutas y contrato OpenAPI

`http.route` recibe una función `HttpRequest → HttpResponse`. El cuerpo, la ruta y el método se consultan en `req.body`, `req.path` y `req.method`. `http.param_int` y `http.query_int` devuelven `Option<Int>`. Un entero válido todavía requiere comprobar su rango.

`http.describe` añade ejemplos y texto. `http.contract` publica esquemas y el estado de éxito esperado, mientras `http.describe_query_int` documenta el rango del filtro y `http.describe_query<T>` cualquier otro [parámetro de la consulta](../guides/swagger#query-parameters). El manejador debe aplicar esas reglas y devolver el estado real. El contrato por sí solo no valida la respuesta.

<<< @/../examples/packages/tasks-api/src/web/routes.vela

### Pruebas ejecutables

El primer caso comprueba el lector JSON. El segundo comprueba confirmación y reversión con SQLite. El tercero levanta Kestrel, comprueba cabeceras y estados, recorre el CRUD y lee el documento OpenAPI.

<<< @/../examples/packages/tasks-api/tests/tasks.vela

## Publicar y operar

En Windows x64, desde el directorio del ejemplo, ejecuta lo siguiente.

~~~powershell
dotnet $vela publish . --target win-x64
& .\target\win-x64\release\bin\main.exe
~~~

Detén antes cualquier instancia que use el puerto 8081. Copia la carpeta completa del artefacto y el directorio `migrations/` al distribuir la aplicación. Arranca desde un directorio de trabajo con las migraciones y permisos para SQLite. El ejecutable requiere los runtimes compatibles de .NET 10 y ASP.NET Core.

::: warning Alcance del ejemplo
El servidor de demostración no implementa identidad de usuario, autorización por tarea, terminación TLS, copias de seguridad ni límites de frecuencia por cliente. Mantén la escucha local hasta completar la [revisión para producción](./produccion).
:::
