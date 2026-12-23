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
| `request_stream`, `stream_read`, `stream_close` | Leer por bloques con tiempo máximo por lectura |
| `set_max_body` | Limitar el cuerpo y devolver 413 si se excede |
| `use_swagger`, `describe` | Servir Swagger en `/swagger` y OpenAPI 3.0.3 en `/swagger/v1/swagger.json` |

Importar el módulo activa `RequiresHttp` y enlaza `Vela.Http.Runtime`. Las excepciones del manejador devuelven `{"error":"internal_error"}`.

En desarrollo, `http.route` permite recibir `HttpRequest` y devolver `HttpResponse`. Prueba los [parámetros, estados y cabeceras](/es/overview/tareas) con el CRUD de tareas.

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

## Protección del cliente {#client-safety-defaults}
El cliente elimina credenciales, cookies y claves de API cuando una redirección cambia de origen o baja de HTTPS a HTTP. Las respuestas en memoria tienen un límite de 32 MiB. Para datos mayores usa `request_stream`. El [ejemplo REST](/es/examples/rest-api) usa `post_with_headers` para autorizar una ruta.

Consulta [OpenAPI y Swagger](/es/guides/swagger) para descripciones, metadatos Bearer, rutas reservadas y la plantilla de API.

::: warning
El servidor usa HTTP sin cifrar. Llama a `http.use_tls` o configura TLS delante del servicio antes de publicarlo. Después [protege las rutas](./protect-api) con roles, políticas y tokens, y añade [filtros y límites](../examples/http-pipeline).
:::
