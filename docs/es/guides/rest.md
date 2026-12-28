---
title: "API REST"
description: "Sirve JSON tipado, cancela peticiones HTTP y lee respuestas UTF-8 por bloques con vela.core.http."
---

# API REST

[Prueba los clientes y servidores locales](../examples/network-services).

`vela.core.http` inicia Kestrel y asigna rutas a funciones de Vela. Los manejadores clásicos devuelven el cuerpo como texto, normalmente JSON.

```vela
include vela.core.http as http;
include vela.core.console as console;

fn main() -> Int {
    let server = http.create_server("127.0.0.1", 0);
    http.get(server, "/health", fn() -> Text {
        return "{\"ok\":true}";
    });
    http.post(server, "/echo", fn(body: Text) -> Text {
        return body;
    });
    let port = http.start(server);
    console.write_line(http.client_get("127.0.0.1", port, "/health"));
    http.stop(server);
    return 0;
}
```

## Operaciones disponibles {#api-surface}

| Llamada | Función |
| --- | --- |
| `create_server(host, port)` | Solicita un puerto libre con `0` |
| `get`, `post`, `put`, `delete` | Registrar rutas |
| `get_with_headers`, `post_with_headers` y variantes | Leer cabeceras para comprobar credenciales |
| `start`, `run`, `stop` | Gestionar la ejecución |
| `client_get`, `client_post` | Realizar peticiones locales |
| `request_send`, `request_get_detailed`, `request_post_detailed` | Obtener estado, cuerpo, cabeceras y URL final |
| `request_*_async`, `stream_read_async` | [Hacer una petición o leer un bloque con cancelación](#async-client) |
| `add_header` | Añadir una cabecera comprobada a una petición |
| `request_stream`, `stream_read`, `stream_close` | [Leer una respuesta por bloques](#streaming) |
| `set_max_body` | Limitar el cuerpo y devolver 413 si se excede |
| `middleware`, `middleware_async` | Añadir una función que ve cada petición antes que su ruta y puede responderla |
| `use_logging` | Escribir una línea JSON por cada petición y cada fallo |
| `rate_limit`, `trust_proxy`, `use_security_headers` | [Limitar a cada cliente, funcionar detrás de un proxy y proteger a los navegadores](./protect-api#limits) |
| `route`, `route_async`, `response`, `created`, `with_header` | [Procesar JSON tipado](#typed-json) y elegir el estado y las cabeceras de la respuesta |
| `use_swagger`, `describe` | Servir Swagger en `/swagger` y OpenAPI 3.0.3 en `/swagger/v1/swagger.json` |

Importar el módulo activa `RequiresHttp` y enlaza `Vela.Http.Runtime`.

Prueba los [parámetros, estados y cabeceras](/es/overview/tareas) con el CRUD de tareas.

## Cliente HTTP asíncrono {#async-client}

Cada llamada devuelve un `Future<T>`. Usa `await` dentro de una función `async fn` para obtener el valor de la tabla. El último argumento es un token de tipo `Cancellation`. Para usar la llamada síncrona, quita `_async` y el token.

| Llamada de `vela.core.http` | Valor tras `await` |
| --- | --- |
| `request_get_async(url, timeout_ms, token)` | `Text` con el cuerpo, incluso si el estado HTTP indica un error |
| `request_post_async(url, body, content_type, timeout_ms, token)` | `Text` con el cuerpo para 2xx; los demás estados lanzan `VelaNetworkException` |
| `request_get_detailed_async(url, headers, timeout_ms, token)` | `HttpResponse` |
| `request_post_detailed_async(url, body, headers, timeout_ms, token)` | `HttpResponse` |
| `request_send_async(method, url, body, headers, timeout_ms, max_redirects, token)` | `HttpResponse` |
| `request_stream_async(url, headers, timeout_ms, token)` | `HttpStream` para un GET |
| `stream_read_async(stream, max_bytes, token)` | `Text` del siguiente bloque |

Usa una URL absoluta HTTP o HTTPS. Pasa `""` si no necesitas cabeceras adicionales o créalas con [`http.add_header`](#client-safety-defaults). Para examinar una respuesta 4xx o 5xx, usa una llamada detallada o `request_send_async`. El `HttpResponse` te da acceso a `.status`, `.headers`, `.url` (tras las redirecciones) y `.body`.

- **Cancelación.** Importa [`vela.concurrent`](./concurrency) como `concurrent`. Crea un token con `concurrent.create()` y llama a `concurrent.cancel(token)` para interrumpir las operaciones pendientes que lo usan. Estas lanzan `VelaCancellationException`.
- **Plazo.** `timeout_ms` es un `Int` positivo en milisegundos. Si la respuesta se guarda en memoria, un solo plazo cubre las redirecciones, las cabeceras y el cuerpo completo. Si se agota el plazo o el cuerpo supera **32 MiB tras la descompresión**, la llamada lanza `VelaNetworkException`.
- **Redirecciones.** `request_send` y `request_send_async` aceptan `max_redirects` de 0 a 50. Usa 0 para examinar la primera redirección. Las demás llamadas `request_*` siguen hasta 10.
- **Llamadas locales.** `client_get` y `client_post` tienen un plazo de 15 segundos y un límite de respuesta de 32 MiB tras la descompresión.

### Leer una respuesta por bloques {#streaming}

Para respuestas grandes usa `request_stream` o `request_stream_async`. Puedes consultar `.status`, `.headers` y `.url` antes de leer. En cuanto abras el flujo, registra `defer http.stream_close(stream);`. Pasa un token a cada lectura asíncrona, aunque sea el mismo que usaste para abrir el flujo.

El plazo de apertura cubre las redirecciones y las cabeceras de respuesta. Cada llamada a `stream_read` o `stream_read_async` dispone de un nuevo plazo de `timeout_ms`. Si el servidor permanece en silencio hasta que se agota el plazo, la lectura lanza `VelaNetworkException`. Dos lecturas simultáneas sobre el mismo flujo también provocan esta excepción.

`max_bytes` debe estar entre **1 y 16 777 216 bytes** (16 MiB). Limita cada lectura de red. Si solo llega parte de un carácter UTF-8, ambas funciones siguen leyendo dentro del mismo plazo. Si el flujo termina a mitad de un carácter, devuelven el carácter de sustitución `U+FFFD` antes de indicar el final.

**Solo `""` indica el final del flujo.** Después de un bloque corto pueden llegar más datos.

### Reutilización de conexiones {#connection-pool}

Las llamadas `request_*` comparten un conjunto de conexiones. Configura estas variables de entorno antes de iniciar el programa. Si falta un valor o es inválido, se usa el predeterminado.

| Variable | Qué controla | Valores admitidos | Predeterminado |
| --- | --- | --- | --- |
| `VELA_HTTP_LIFETIME_SECONDS` | Vida de una conexión en segundos | 1–86 400 | 120 |
| `VELA_HTTP_IDLE_SECONDS` | Segundos que se conserva una conexión sin usar | 1–86 400 | 60 |
| `VELA_HTTP_CONNECTIONS` | Máximo de conexiones por servidor | 1–65 536 | 2 147 483 647 |

El límite de inactividad se aplica entre peticiones. `timeout_ms` controla cuánto puede esperar una lectura a que lleguen datos.

## Rutas con JSON tipado {#typed-json}

Registra `http.route(server, method, path, handler)` antes de iniciar el servidor. El manejador recibe un `HttpRequest` y devuelve un `HttpResponse`. Para una función `async fn`, usa `http.route_async` con los mismos argumentos. Pasa `request.cancellation` a las llamadas salientes para dejar de esperar si el cliente se desconecta.

El compilador reconoce dos atajos que evitan crear texto intermedio cuando hay bytes UTF-8 disponibles:

- **Lectura.** Pasa `request.body` o `reply.body` directamente a [una función de lectura de JSON](./json#functions), donde la variable sea de tipo `HttpRequest` o `HttpResponse`. `json.read<T>` devuelve un `Result<T, Text>` con el valor o un diagnóstico. `json.read_partial<T>` también acepta campos desconocidos, pero sigue rechazando campos obligatorios ausentes, campos conocidos duplicados y tipos incorrectos. `json.deserialize<T>` devuelve un `Option<T>`.
- **Escritura.** Usa `http.response(200, json.serialize(item))` o `http.created("/items/1", json.serialize(item))`. `created` fija el estado 201 y usa la ruta local como valor de `Location`. El tipo de contenido predeterminado es `application/json; charset=utf-8`.

Puedes seguir leyendo `.body` como `Text`. Si guardas primero el texto en una variable, se usa la vía habitual de texto con las mismas reglas de validación de JSON.

El servidor acepta cuerpos de petición de hasta **1 MiB** por defecto. Llama a `http.set_max_body(server, bytes)` antes de iniciarlo para cambiar el límite. El servidor ajusta el valor al intervalo de 256 bytes a 64 MiB y responde con **413** si la petición es demasiado grande.

Este ejemplo local envía un registro por POST y después lee dos letras con un límite de un byte por lectura de red:

```vela
include vela.core.http as http;
include vela.core.json as json;
include vela.concurrent as concurrent;

record Item { @required name: Text; }

fn echo(request: HttpRequest) -> HttpResponse {
    match json.read<Item>(request.body) {
        case Ok(item) { return http.response(200, json.serialize(item)); }
        case Err(problem) { return http.response(400, json.quote(problem)); }
    }
}

async fn main() -> Void {
    let server = http.create_server("127.0.0.1", 0);
    http.route(server, "POST", "/echo", echo);
    http.route(server, "GET", "/letters", fn(req: HttpRequest) -> HttpResponse {
        return http.with_header(http.response(200, "éñ"), "Content-Type", "text/plain");
    });
    let port = http.start(server);
    defer http.stop(server);
    let url = $"http://127.0.0.1:{port}";
    let token = concurrent.create();
    let headers = http.add_header("", "Content-Type", "application/json");
    let body = json.serialize(Item("café"));
    let reply = await http.request_post_detailed_async(url + "/echo", body, headers, 5000, token);
    if reply.status != 200 {
        print(reply.status);
        print(reply.body);
        return;
    }
    match json.read<Item>(reply.body) {
        case Ok(item) { print(item.name); }
        case Err(problem) { print(problem); }
    }

    let stream = await http.request_stream_async(url + "/letters", "", 5000, token);
    defer http.stream_close(stream);
    if stream.status != 200 { print(stream.status); return; }
    while true {
        let chunk = await http.stream_read_async(stream, 1, token);
        if chunk == "" { break; }
        print(chunk);
    }
}
```

Imprime `café`, `é` y `ñ` en líneas separadas. Cambia `Item("café")` por `Item("")` para ver cómo la ruta devuelve 400 si el nombre está vacío.

## Limitar el trabajo simultáneo y guardar datos públicos en caché {#server-load}

Antes de iniciar el servidor, `http.set_concurrency(server, maximum)` fija un límite de 1 a 65 536 peticiones simultáneas. Las que exceden el límite reciben un 503 con una espera de un segundo antes de reintentar. Mide también las peticiones rechazadas.

Usa `http.cached_get(server, path, seconds, create)` solo para texto público independiente de quién haga la petición. La vigencia es de 1 a 3600 segundos. Los filtros siguen ejecutándose. Las peticiones con parámetros en la URL, credenciales, cookies o `Cache-Control` omiten la entrada compartida. Las respuestas de más de 1 MiB se sirven sin almacenarlas. Si el cliente admite gzip, puede recibir una copia comprimida cuando ahorra espacio. Varias peticiones simultáneas sin una entrada vigente pueden invocar `create` más de una vez.

Para un arreglo JSON en memoria, `json.each(text, visit)` entrega el texto JSON original de cada elemento, incluidas las comillas de las cadenas. Devolver `false` detiene la lectura antes de analizar el elemento siguiente. El recuento incluye el que detuvo el recorrido. Recorre todo el arreglo para validar la entrada completa.

## Filtros {#filters}

`http.middleware` añade una función que se ejecuta antes de cualquier respuesta del servidor: rutas con tipos, `get`, `post`, `put`, `delete`, controladores, GraphQL, Swagger, WebSocket y direcciones sin ruta. Los filtros se ejecutan en orden, y la primera respuesta termina la petición.

```vela
http.middleware(server, fn(request: HttpRequest) -> Option<HttpResponse> {
    if crypto.constant_time_equals(http.header(request, "X-Key"), key) {
        return none<HttpResponse>();
    }
    return some<HttpResponse>(http.response(401, "{}"));
});
```

- `request.path` tiene la forma que la ruta tiene en el programa, escriba lo que escriba el cliente. En una dirección sin ruta es la que llegó.
- `/health/live` y `/health/ready` responden sin pasar por los filtros, porque los sistemas que las consultan no envían credenciales. Devuelven un estado y ningún dato.
- `http.use_jwt` comprueba sus tokens antes que los filtros.

## Fallos de una ruta {#handler-failures}

Cuando una ruta falla, el cliente recibe el estado 500 y `{"error":"internal_error"}`, porque el motivo puede contener datos privados. El servidor escribe el motivo y su línea en la salida de errores, o en el registro si llamaste a `http.use_logging`:

```text
error: GET /orders/{id}: The database is locked. (src/orders.vela:18:12)
```

La línea nombra la ruta y no la dirección, que puede contener datos personales. `VELA_BACKTRACE=1` añade la traza de .NET. Una petición que llega incompleta devuelve 400 y no cuenta como un fallo del programa.

## Controladores {#controllers}

Un controlador es una clase cuyos métodos responden a peticiones. La ruta de cada método sigue a la del controlador, y una ruta vacía es la del propio controlador.

```vela
include vela.core.http as http;

@controller("/items")
class Items() {
    @route("GET", "")
    fn list(req: HttpRequest) -> HttpResponse {
        return http.response(200, "[]");
    }

    @route("GET", "/{id}")
    fn find(req: HttpRequest) -> HttpResponse {
        return http.response(200, http.param(req, "id"));
    }
}

fn main() -> Void {
    let server = http.create_server("127.0.0.1", 0);
    http.controller(server, Items());
    let port = http.start(server);
    print(http.client_get("127.0.0.1", port, "/items"));
    print(http.client_get("127.0.0.1", port, "/items/7"));
    http.stop(server);
}
```

Imprime `[]` y `7`.

## Cabeceras de la respuesta {#response-headers}

`http.with_header` devuelve la respuesta con una cabecera más. Una segunda llamada con el mismo nombre sustituye el valor. `Set-Cookie` es la excepción, porque una respuesta puede crear varias cookies.

```vela
http.route(server, "GET", "/report.csv", fn(request: HttpRequest) -> HttpResponse {
    let report = http.with_header(http.response(200, "id\n1"), "Content-Type", "text/csv");
    return http.with_header(report, "Cache-Control", "no-store");
});
```

La función lanza `VelaNetworkException` si el valor contiene un salto de línea u otro carácter de control, de modo que un valor que envía un usuario no puede añadir una cabecera ni cambiar el cuerpo. Un valor solo admite caracteres ASCII visibles y espacios. El servidor escribe `Content-Length`, `Transfer-Encoding` y `Connection`, y un programa no puede asignarlas.

## Fallos {#failures}

Un puerto ocupado, una conexión rechazada, un tiempo agotado y una dirección incorrecta lanzan `VelaNetworkException`. `client_get` y `request_post` también la lanzan cuando el estado no es de éxito. `client_post` y `request_get` devuelven el cuerpo y no muestran el estado. Usa `request_send` o las funciones `_detailed` para leer el estado. Consulta el [ejemplo completo](./failures).

## Protección del cliente {#client-safety-defaults}

El cliente no guarda cookies. Un programa que necesita la sesión de otro servicio lee `Set-Cookie` de las cabeceras de la respuesta y la envía en la cabecera `Cookie`, así que la sesión de un usuario nunca va en la petición de otro.

Si una redirección exige reenviar un cuerpo no vacío a otro esquema, host o puerto, el cliente lanza `VelaNetworkException` antes de contactar con el nuevo origen. Esto también se aplica a `client_post`. Una redirección 301, 302 o 303 de un POST se convierte en un GET sin cuerpo. Pasa un único tipo de contenido válido, como `application/json`, a `request_post` y `request_post_async`.

Cuando una redirección cambia el esquema, el host o el puerto, solo la siguen estas cabeceras: `Accept`, `Accept-Encoding`, `Accept-Language`, `Cache-Control`, `Content-Type`, `Content-Encoding`, `Content-Language`, `If-Modified-Since`, `If-None-Match`, `Range` y `User-Agent`. Antes de enviar credenciales o un cuerpo al destino de una redirección, desactiva las redirecciones, comprueba que `Location` apunte a un origen de confianza y envía otra petición.

Las cabeceras de una petición son líneas de texto. Créalas con `http.add_header`, que lanza `VelaNetworkException` si un nombre o un valor contiene un salto de línea:

```vela
let headers = http.add_header("", "X-User", name);
let all = http.add_header(headers, "Accept", "application/json");
let answer = http.request_send("GET", url, "", all, 5000, 5);
```

El [ejemplo REST](/es/examples/rest-api) usa `post_with_headers` para autorizar una ruta.

Consulta [OpenAPI y Swagger](/es/guides/swagger) para descripciones, metadatos Bearer, rutas reservadas y la plantilla de API.

::: warning
El servidor usa HTTP sin cifrar. Llama a `http.use_tls`, que acepta TLS 1.2 y 1.3, o configura TLS delante del servicio antes de publicarlo. Después [protege las rutas](./protect-api) con roles, políticas y tokens, y añade [filtros y límites](../examples/http-pipeline).
:::
