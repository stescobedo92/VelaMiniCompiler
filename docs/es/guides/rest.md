---
title: "API REST"
description: "Registra rutas en Kestrel y consume servicios con el cliente HTTP."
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
| `add_header` | Añadir una cabecera comprobada a una petición |
| `request_stream`, `stream_read`, `stream_close` | Leer por bloques con tiempo máximo por lectura |
| `set_max_body` | Limitar el cuerpo y devolver 413 si se excede |
| `middleware`, `middleware_async` | Añadir una función que ve cada petición antes que su ruta y puede responderla |
| `use_logging` | Escribir una línea JSON por cada petición y cada fallo |
| `rate_limit`, `trust_proxy`, `use_security_headers` | [Limitar a cada cliente, funcionar detrás de un proxy y proteger a los navegadores](./protect-api#limits) |
| `route`, `response`, `created`, `with_header` | Elegir el estado y las cabeceras de la respuesta |
| `use_swagger`, `describe` | Servir Swagger en `/swagger` y OpenAPI 3.0.3 en `/swagger/v1/swagger.json` |

Importar el módulo activa `RequiresHttp` y enlaza `Vela.Http.Runtime`.

En desarrollo, `http.route` permite recibir `HttpRequest` y devolver `HttpResponse`. Prueba los [parámetros, estados y cabeceras](/es/overview/tareas) con el CRUD de tareas.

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

Cuando una redirección cambia de origen o baja de HTTPS a HTTP, solo la siguen las cabeceras que no pueden ser secretas: `Accept`, `Accept-Encoding`, `Accept-Language`, `Cache-Control`, `Content-Type`, `Content-Encoding`, `Content-Language`, `If-Modified-Since`, `If-None-Match`, `Range` y `User-Agent`. Para enviar una clave al segundo servidor, pasa `0` como último argumento de `request_send`, lee `Location` y envía otra petición.

Las cabeceras de una petición son líneas de texto. Créalas con `http.add_header`, que lanza `VelaNetworkException` si un nombre o un valor contiene un salto de línea:

```vela
let headers = http.add_header("", "X-User", name);
let all = http.add_header(headers, "Accept", "application/json");
let answer = http.request_send("GET", url, "", all, 5000, 5);
```

Las respuestas en memoria tienen un límite de 32 MiB. Para datos mayores usa `request_stream`. El [ejemplo REST](/es/examples/rest-api) usa `post_with_headers` para autorizar una ruta.

Consulta [OpenAPI y Swagger](/es/guides/swagger) para descripciones, metadatos Bearer, rutas reservadas y la plantilla de API.

::: warning
El servidor usa HTTP sin cifrar. Llama a `http.use_tls`, que acepta TLS 1.2 y 1.3, o configura TLS delante del servicio antes de publicarlo. Después [protege las rutas](./protect-api) con roles, políticas y tokens, y añade [filtros y límites](../examples/http-pipeline).
:::
