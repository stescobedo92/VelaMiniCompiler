---
title: "A complete Tasks REST API"
description: "Build and test an HTTP API with typed JSON, dependency injection, SQLite transactions, status codes, OpenAPI and interactive Swagger UI."
---

# A complete Tasks REST API

This [runnable project](https://github.com/stescobedo92/VelaMiniCompiler/tree/v0.13.0/examples/packages/tasks-api) connects input records, a SQLite repository and HTTP routes. Try the five task operations in Swagger and repeat them in tests with an isolated database.

::: info Vela 0.13.0
Start in the [0.13.0 checkout](../examples/#setup). Use `vela` in place of `dotnet $vela` with the installed distribution, or [build the CLI](./modulos#preparar-la-cli) first. Run the tests **inside the package directory** so SQLite can find `migrations/`.
:::

## Run locally {#ejecutar-en-local}

~~~powershell
Set-Location examples/packages/tasks-api
dotnet $vela check .
dotnet $vela test . --coverage
dotnet $vela run .
~~~

Open [Swagger UI](http://127.0.0.1:8081/swagger) or the [OpenAPI document](http://127.0.0.1:8081/swagger/v1/swagger.json) on the computer running the server. The process listens on loopback. Press `Ctrl+C` to stop it.

The application runs the migrations in `migrations/` on startup and stores data in `ejemplo-tareas.db` in the working directory. Tests use `:memory:` and a temporary port. The application limits request bodies to 8192 bytes and lists to 100 items.

The [tasks application](../guides/apps#offline) for the web, Android and the desktop uses this API. A browser needs permission to call it from another address. Set `TAREAS_ORIGEN` to the address of the site, such as `http://localhost:8096`, before you start the server.

## Exercise a task's lifecycle {#probar-el-ciclo-de-una-tarea}
In Swagger, open `POST /tareas`, click **Try it out**, then **Execute**. Copy the `id` from the response into the path field for the remaining operations. To list tasks, use the optional `limite` field.

| Operation | Input | Expected result |
| --- | --- | --- |
| `GET /health` | No body | `200` and `{"ok":true}`. Checks that the service responds. |
| `POST /tareas` | `{"titulo":"Revisar informe"}` | `201`, a task in state `pendiente` and a `Location` header |
| `GET /tareas?limite=10` | Integer from 1 to 100, default 20 | `200` and an array ordered by descending id |
| `GET /tareas/{id}` | Positive integer id | `200` with the task or `404` |
| `PUT /tareas/{id}` | `{"estado":"completada"}` or `{"estado":"pendiente"}` | `200` with the updated task or `404` |
| `DELETE /tareas/{id}` | Positive integer id | `204` with an empty body or `404` if already removed |

Run the same flow in a second PowerShell 7 console. Using the server's `Location` header makes it work even when the table already contains tasks.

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

On a fresh database, the first response includes `Location: /tareas/1` and this body.

~~~json
{
  "id": 1,
  "titulo": "Revisar informe",
  "estado": "pendiente"
}
~~~

The **Response** panel formats live JSON, including arrays from `GET /tareas`, with two-space indentation. See the [formatted list](./support#swagger) for an example. The response sent to HTTP clients stays unchanged.

### Reject invalid input {#rechazar-entradas-invalidas}
Try these cases without changing stored data.

~~~powershell
$opciones = @{ Method = 'Post'; ContentType = 'application/json'; SkipHttpErrorCheck = $true }
foreach ($json in @('{}', '{"titulo":"  "}', '{"titulo":"a","extra":1}', '{"titulo":"a","titulo":"b"}')) {
    $r = Invoke-WebRequest "$base/tareas" @opciones -Body $json
    "$($r.StatusCode) $($r.Content)"
}
(Invoke-WebRequest "$base/tareas?limite=101" -SkipHttpErrorCheck).StatusCode
~~~

Expect `400`. For creation, the error body is `{"error":"titulo_invalido"}`. Oversized bodies return `413`. Content types other than `application/json` on creation or status changes return `415`. An unexpected handler error returns `500` without internal details.

## Implementation {#como-esta-construido}

### Input and output records {#contratos-de-entrada-y-salida}
`json.deserialize<T>` returns `Option<T>`. It requires the record's fields and rejects malformed JSON, nulls in fields that are not optional, incompatible types, unknown properties and duplicate keys. `@required` also rejects empty or whitespace-only text. `@max_length(120)` counts UTF-16 code units before trimming. `json.serialize` uses the declared field names.

The compiler generates the code that reads and writes each record. The [JSON guide](../guides/json) has every type and `json.read`, which also gives the reason of a refusal. The repository binds typed parameters and returns `List<Tarea>` from `db.query_many<Tarea>`. The route calls `json.serialize` and declares the same type in OpenAPI. See the [nested record example](./development#data).

<<< @/../examples/packages/tasks-api/vela.toml

<<< @/../examples/packages/tasks-api/src/domain/models.vela

### Migration and data access {#migracion-y-acceso-a-datos}
The schema constrains the title length and allowed states. `db.query_one<Tarea>` uses positional parameters and requires one compatible row. It returns `None` when there are no rows and reports an error on multiple rows or a shape mismatch. Each write using `RETURNING` obtains the result from the same statement.

<<< @/../examples/packages/tasks-api/migrations/001_tasks.sql

The repository takes a connection and a mutex. `defer` releases the mutex even if a query fails. This design allows one operation at a time on the connection. Under concurrent load, measure wait times and evaluate other connection strategies.

<<< @/../examples/packages/tasks-api/src/data/repository.vela

### Dependency injection and startup {#inyeccion-de-dependencias-y-arranque}
The composition root registers the repository by interface and enables provider validation. The program opens and closes the connection. Tests substitute an in-memory database for the file.

<<< @/../examples/packages/tasks-api/src/main.vela

### Routes and OpenAPI {#rutas-y-contrato-openapi}
`http.route` takes an `HttpRequest → HttpResponse` handler. Read the body, path and method from `req.body`, `req.path` and `req.method`. `http.param_int` and `http.query_int` return `Option<Int>`. Check the range after parsing.

`http.describe` adds examples and text. `http.contract` publishes schemas and the expected success status. `http.describe_query_int` documents the filter range, and `http.describe_query<T>` any other [parameter of the query](../guides/swagger#query-parameters). The handler enforces these rules and returns the actual status. The contract alone does not validate responses.

<<< @/../examples/packages/tasks-api/src/web/routes.vela

### Executable tests {#pruebas-ejecutables}
The first case exercises the JSON reader. The second checks SQLite commit and rollback. The third starts Kestrel, checks headers and status codes, runs the CRUD lifecycle and reads the OpenAPI document.

<<< @/../examples/packages/tasks-api/tests/tasks.vela

## Publish and operate {#publicar-y-operar}
On Windows x64, run these commands in the example directory.

~~~powershell
dotnet $vela publish . --target win-x64
& .\target\win-x64\release\bin\main.exe
~~~

Stop any other instance using port 8081 first. Distribute the entire output folder and the `migrations/` directory. Start the executable in a working directory with migrations and permissions for SQLite. It requires compatible .NET 10 and ASP.NET Core runtimes.

::: warning Example scope
The demo lacks user identity, per-task authorization, TLS termination, backups and per-client rate limits. Keep it on loopback until you complete the [production review](./produccion).
:::
