---
title: "API con Swagger"
description: "Genera documentación de OpenAPI y prueba la interfaz integrada."
---

# API con Swagger

El programa `examples/api-swagger.vela` solicita un puerto libre mediante `0`, lee el documento y la interfaz y se detiene. Para navegar de forma interactiva, usa `http.run(server)` con un puerto conocido.

```vela
include vela.core.http as http;
include vela.core.console as console;
include vela.core.text as text;

fn main() -> Int {
    let server = http.create_server("127.0.0.1", 0);
    http.use_swagger(server, "Orders API", "v1", "A small orders API with Swagger UI.");
    http.describe(
        server, "GET", "/health", "Health check", "Returns service health.",
        "System", "", "{\"ok\":true}", false
    );
    http.describe(
        server, "POST", "/orders", "Create order", "Echoes a new order payload.",
        "Orders", "{\"item\":\"book\",\"quantity\":1}", "{\"accepted\":true}", true
    );
    http.get(server, "/health", fn() -> Text { return "{\"ok\":true}"; });
    http.post_with_headers(server, "/orders", fn(body: Text, headers: Text) -> Text {
        return body;
    });

    let port = http.start(server);
    let document = http.client_get("127.0.0.1", port, "/swagger/v1/swagger.json");
    let ui = http.client_get("127.0.0.1", port, "/swagger");
    http.stop(server);
    console.write_line("OpenAPI bytes: " + text.from_int(text.length(document)));
    console.write_line("Swagger UI bytes: " + text.from_int(text.length(ui)));
    return 0;
}
```

La salida informa de las longitudes del JSON y del HTML integrado. Los tamaños cambian con las descripciones y la interfaz. Comprueba que ambos recursos respondan y que el contrato incluya `/health` y `/orders`.

- Activa `use_swagger` de forma explícita en un servidor propio. La plantilla `vela new api` ya lo incluye.
- `describe` admite ejemplos y metadatos Bearer. La aplicación debe autenticar al solicitante.
- El manejador de `/orders` debe verificar la autorización antes de procesar la solicitud.
- La aplicación sirve el documento y la interfaz sin depender de una CDN.

En [la API de tareas](/es/overview/tareas) puedes ejecutar un GET y ver el JSON real con sangría.

Siguiente paso · [Ventana con pestañas y árbol](/es/examples/gui-workspace).
