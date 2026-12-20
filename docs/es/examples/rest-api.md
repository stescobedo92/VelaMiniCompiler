---
title: "API REST con una ruta autorizada"
description: "Valida cabeceras en una ruta local y consulta el resultado con el cliente HTTP."
---

# API REST con una ruta autorizada

Este ejemplo amplía `examples/api-rest.vela` con una ruta que recibe cabeceras. El servidor elige un puerto libre, se llama a sí mismo y se detiene al terminar.

```vela
include vela.core.http as http;
include vela.core.console as console;
include vela.core.text as text;

fn main() -> Int {
    let server = http.create_server("127.0.0.1", 0);
    http.get(server, "/health", fn() -> Text {
        return "{\"ok\":true}";
    });
    http.post_with_headers(server, "/secure", fn(body: Text, headers: Text) -> Text {
        if text.contains(headers, "Authorization: Bearer dev-secret") {
            return "{\"granted\":true}";
        }
        return "{\"granted\":false}";
    });
    let port = http.start(server);
    console.write_line(http.client_get("127.0.0.1", port, "/health"));
    let denied = http.request_post_detailed(
        $"http://127.0.0.1:{port}/secure", "{}", "", 5000);
    console.write_line(denied.body);
    http.stop(server);
    return 0;
}
```

La salida muestra el resultado de las solicitudes.

```text
{"ok":true}
{"granted":false}
```

- Los manejadores de `post_with_headers` reciben `(body, headers)`, con un par `Nombre: Valor` por línea. Así puedes validar un token, una clave de API o una firma.
- Si el manejador lanza una excepción, el cliente recibe `{"error":"internal_error"}` con estado 500 y sin detalles internos.
- `request_post_detailed` devuelve estado, cuerpo, cabeceras y URL final. Las cabeceras de credenciales no cruzan a otro origen en una redirección.

Para mantener el servidor activo hasta pulsar Ctrl+C, sustituye el arranque y las llamadas de prueba por `http.run(server)`.

Siguiente paso · [Procesamiento concurrente](/es/examples/concurrent-pipeline).
