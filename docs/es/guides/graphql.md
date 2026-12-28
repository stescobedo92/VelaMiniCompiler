---
title: "GraphQL"
description: "Crea una API GraphQL tipada con consultas, mutaciones, suscripciones, lotes y límites."
---

# GraphQL

Declara tus datos como registros y enumeraciones de Vela y conecta funciones a los campos. El compilador obtiene el esquema GraphQL de esos tipos y comprueba cada función con él.

::: info Desde Vela 0.8.0
Los campos tipados necesitan Vela 0.8.0 o posterior. La versión 0.7.0 solo admite [campos que devuelven texto JSON](#json) y una parte pequeña de la sintaxis de consulta.
:::

## Responder una consulta tipada {#start}

```sh
vela run examples/api-graphql.vela
```

<<< @/../examples/api-graphql.vela

```json
{"data":{"orders":[{"id":1,"note":"Call first"}]}}
```

`gql.query<Search, List<Order>>` nombra primero los argumentos y al final el resultado. Cada campo de `Search` se convierte en un argumento, y un campo opcional en un argumento opcional. La respuesta contiene solo los campos que eligió el cliente, en el orden de la petición.

## Añadir campos {#fields}

| Operación | Función | Uso |
| --- | --- | --- |
| `gql.query<R>`, `gql.query<Args, R>` | `fn() -> R`, `fn(args: Args) -> R` | Leer datos |
| `gql.mutation<R>`, `gql.mutation<Args, R>` | Igual que una consulta | Cambiar datos. Las mutaciones de una petición se ejecutan en orden. |
| `gql.field<Parent, R>`, `gql.field<Parent, Args, R>` | `fn(parent: Parent) -> R` | Calcular un campo de un registro |
| `gql.batch<Parent, R>`, `gql.batch<Parent, Args, R>` | `fn(parents: List<Parent>) -> List<R>` | Cargar un campo de muchos registros a la vez |
| `gql.subscription<R>`, `gql.subscription<Args, R>` | `fn() -> Channel<R>` | Enviar eventos |

El primer argumento de cada llamada es el esquema y el segundo, el nombre del campo. Un cuarto argumento de texto describe el campo. La función también puede:

- recibir `HttpRequest` como último parámetro, por ejemplo para leer una cabecera
- devolver `Result<R, Text>`, donde `err` se convierte en un error que el cliente puede leer
- ser `async`

Añade todos los campos antes de montar el esquema o ejecutar una consulta. Un esquema necesita al menos una consulta.

## Cómo se traducen los tipos {#types}

| Vela | GraphQL |
| --- | --- |
| `Int`, `Bool`, `Text` | `Int`, `Boolean`, `String` |
| `Float`, `Double` | `Float` |
| `Uuid` | `ID` |
| `UInt`, `Long`, `Decimal`, `Date`, `Bytes` | Un escalar con el mismo nombre |
| `List<T>` | `[T!]!` |
| `T?` | Un `T` que admite null |
| `record` | Un objeto, o un objeto de entrada llamado `…Input` si es un argumento |
| `enum` sin datos | Una enumeración |
| `enum` con un registro distinto en cada variante | Una unión |

Los comentarios de documentación y `@deprecated` aparecen en el esquema. `Page<Order>` se llama `PageOfOrder`. El compilador informa de `VEL3051` si GraphQL no puede representar un tipo o un nombre. [`@required` y `@max_length`](../examples/data-formats#yaml) también validan los argumentos.

## Ejecutar una API completa {#books}

El paquete `examples/packages/books-graphql` guarda libros en SQLite. Tiene páginas, una búsqueda que devuelve una unión, una mutación protegida y una suscripción.

::: code-group

<<< @/../examples/packages/books-graphql/src/web/schema.vela [schema.vela]

<<< @/../examples/packages/books-graphql/src/data/catalog.vela [catalog.vela]

<<< @/../examples/packages/books-graphql/src/domain/models.vela [models.vela]

<<< @/../examples/packages/books-graphql/src/web/news.vela [news.vela]

<<< @/../examples/packages/books-graphql/src/main.vela [main.vela]

:::

Ejecuta las pruebas y después inicia el servidor desde la carpeta del paquete.

::: code-group

```powershell [PowerShell]
Set-Location examples/packages/books-graphql
vela test .
$env:BOOKS_API_KEY = "secret"
vela run .
```

```sh [sh]
cd examples/packages/books-graphql
vela test .
BOOKS_API_KEY=secret vela run .
```

:::

En otra terminal, pide una página de libros con sus autores.

```sh
curl http://127.0.0.1:8082/graphql -H "Content-Type: application/json" \
  -d '{"query":"{ books(first: 2) { items { title author { name } } next } }"}'
```

```json
{"data":{"books":{"items":[{"title":"Notes","author":{"name":"Ada Lovelace"}},{"title":"Compilers","author":{"name":"Grace Hopper"}}],"next":2}}}
```

`vela run . -- --sdl` escribe el esquema para un generador de clientes. También puedes abrir la dirección en un cliente GraphQL, porque la introspección está activa.

## Evitar una consulta por fila {#batch}

Un `gql.field` que lee la base de datos se ejecuta una vez por cada padre. Con 50 libros son 50 sentencias. `gql.batch` recibe todos los padres de un nivel en una llamada. En el ejemplo, `authors_of` lee todos los autores con una sola sentencia.

Devuelve un resultado por cada padre y en el mismo orden. Si la cantidad no coincide, el campo falla.

## Informar de errores {#errors}

Un resultado `err` llega al cliente con su posición y su ruta. Esta es la respuesta a `add_book` sin clave.

```json
{"data":null,"errors":[{"message":"Send a valid key in 'X-Api-Key'.","locations":[{"line":1,"column":12}],"path":["add_book"]}]}
```

Un campo que falla se convierte en null en el campo opcional más cercano. Declara un campo como `T?` si el resto de la respuesta sirve sin él. Una excepción llega al cliente solo como `The field could not be resolved.` Usa `gql.on_error` para registrar el mensaje original en el servidor.

## Enviar eventos {#subscriptions}

Una suscripción devuelve un `Channel`. El servidor envía cada valor como un [evento SSE](https://html.spec.whatwg.org/multipage/server-sent-events.html).

```sh
curl -N -H "Accept: text/event-stream" \
  "http://127.0.0.1:8082/graphql?query=subscription%7Bbook_added%7Btitle%7D%7D"
```

Añade un libro desde otra terminal.

```sh
curl http://127.0.0.1:8082/graphql -H "Content-Type: application/json" -H "X-Api-Key: secret" \
  -d '{"query":"mutation { add_book(author_id: 1, title: \"Engines\", stock: 1) { id } }"}'
```

La primera terminal muestra el evento.

```text
event: next
data: {"data":{"book_added":{"title":"Engines"}}}
```

El servidor cierra el canal cuando el cliente se desconecta, cuando lo cierras tú o cuando el servidor se detiene. Envía con `try_send`, como hace `news.vela`, para que un cliente lento no retrase a los demás.

## Proteger una API pública {#limits}

| Límite | Valor inicial | Cómo cambiarlo |
| --- | --- | --- |
| Niveles de campos | 20 | `gql.limits(schema, niveles, campos, elementos)` |
| Campos de todas las operaciones del documento, con los fragmentos expandidos | 2000 | `gql.limits` |
| Elementos de listas en una respuesta | 100 000 | `gql.limits` |
| Tamaño de una respuesta | 102 400 000 bytes | `gql.limits`: 1024 bytes por elemento, y 16 MiB como mínimo |
| Tamaño de los argumentos que leen los campos | 1 MiB más 10 veces el tamaño del documento y sus variables | `gql.limits`: cada campo por encima de 2048 añade 512 bytes |
| Anidamiento del texto del documento | 64 | Fijo |
| Caracteres de un nombre, como un alias | 256 | Fijo |
| Cuerpo de la petición | El límite del servidor | `http.set_max_body(server, bytes)` |

- Comprueba los permisos dentro de la función, o para toda la ruta con `http.middleware`. Con alias, un cliente puede pedir el mismo campo varias veces.
- Un argumento cuenta cada vez que un campo lo lee, también a través de una variable o de un fragmento. Una petición que supera este límite se rechaza antes de ejecutar ningún campo. Los argumentos escritos en el documento también deben cumplirlo sin contar las variables, con todas sus operaciones y los campos que quita `@skip`. En una suscripción, cada evento vuelve a leer los argumentos de los campos anidados.
- Llama a `gql.introspection(schema, false)` para ocultar el esquema a los clientes.
- Limita el tamaño de cada página en la función, como hace `find` en el ejemplo. El tamaño de una respuesta se comprueba mientras se escribe, después de ejecutar sus funciones, así que ese límite no reduce lo que ellas leen o guardan en memoria.
- Añade TLS, autenticación y [límites de peticiones](../overview/development#web) como en cualquier otra ruta.

## Reglas de HTTP {#http}

La ruta sigue [GraphQL over HTTP](https://graphql.github.io/graphql-over-http/draft/).

| Petición | Resultado |
| --- | --- |
| `POST` con `application/json` | Cualquier operación |
| `GET` con `query`, `variables` y `operationName` | Consultas y suscripciones. Una mutación devuelve 405. |
| Otro tipo de contenido | 415 |
| Un cuerpo que no es JSON | 400 |
| Un documento inválido | 200, o 400 si el cliente acepta `application/graphql-response+json` |
| Una suscripción sin `Accept: text/event-stream` | 406 |

El tipo de contenido JSON es obligatorio porque un navegador no puede enviarlo a otro sitio sin permiso. Así se evitan las peticiones falsificadas.

## Probar sin servidor {#test}

`gql.execute(schema, documento)` devuelve la respuesta como texto. Un tercer argumento contiene las variables en JSON.

```vela
assert gql.execute(schema, "{ books(availability: SoldOut) { items { id } } }")
    == "{\"data\":{\"books\":{\"items\":[{\"id\":2}]}}}";
```

## Devolver texto JSON {#json}

Sin argumentos de tipo, `gql.query`, `gql.query_args` y `gql.mutation` aceptan funciones que devuelven texto JSON. El campo tiene el tipo escalar `JSON`, así que los clientes no pueden elegir sus partes. Usa esta forma solo con datos cuya estructura no conoces de antemano.

```vela
gql.query(schema, "hello", fn() -> Text { return "\"world\""; });
```

## Límites actuales {#pending}

- No hay interfaces ni directivas propias. Usa una unión para un campo que devuelve registros distintos.
- Una petición contiene un documento. No hay lotes de peticiones, subida de archivos, `@defer`, consultas guardadas ni suscripciones por WebSocket.
