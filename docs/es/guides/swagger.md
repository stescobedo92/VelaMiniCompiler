---
title: "OpenAPI y Swagger"
description: "Documenta rutas, consulta ejemplos y prueba peticiones desde el navegador."
---

# OpenAPI y Swagger

[Crea y consulta tareas en la interfaz interactiva de Swagger](../overview/tareas).

El [ejemplo de tareas](/es/overview/support#swagger) muestra los esquemas de registros y arreglos, los parámetros de ruta y consulta y el JSON con sangría en el panel **Response**.

Con `vela.core.http` puedes iniciar la aplicación, abrir `/swagger` y ejecutar peticiones. Llama a `http.use_swagger` antes de `start` o `run`.

```vela
include vela.core.http as http;

fn main() -> Int {
    let server = http.create_server("127.0.0.1", 8080);
    http.use_swagger(server, "Orders API", "v1", "Order operations.");
    http.get(server, "/health", fn() -> Text {
        return "{\"ok\":true}";
    });
    return http.run(server);
}
```

Abre cualquiera de estas direcciones.

- `http://127.0.0.1:8080/swagger`
- `http://127.0.0.1:8080/swagger/index.html`
- `http://127.0.0.1:8080/swagger/v1/swagger.json`

Los proyectos de `vela new api <nombre>` activan Swagger y describen las rutas iniciales.

## Describir operaciones {#describing-operations}
Cada ruta obtiene un identificador de operación, un resumen y una etiqueta. Usa `http.describe` antes o después de registrar la ruta para incluir documentación, ejemplos, una agrupación o autorización Bearer.

```vela
http.describe(
    server,
    "POST",
    "/orders",
    "Create order",
    "Creates an order and returns the accepted payload.",
    "Orders",
    "{\"item\":\"book\",\"quantity\":1}",
    "{\"accepted\":true}",
    true
);
http.post_with_headers(server, "/orders", fn(body: Text, headers: Text) -> Text {
    return body;
});
```

Tras la ruta se pasan resumen, descripción, etiqueta, ejemplo de solicitud, ejemplo de respuesta y un booleano que indica si se requiere Bearer.

Para manejadores de texto el contrato usa cadenas `application/json` con ejemplos opcionales. `http.contract` declara esquemas tipados, el estado de éxito y, en un alta con 201, la cabecera `Location`. `http.describe_query_int` documenta parámetros enteros.

## Parámetros de consulta {#query-parameters}

`http.describe_query<T>` documenta un parámetro de la consulta. La ruta debe venir de `http.route`, cuyo manejador puede leer la consulta. Antes describe la ruta y registra su contrato. `T` es `Text`, `Bool`, `Int`, `Long`, `UInt`, `Float`, `Double`, `Decimal`, `Uuid` o `Date`. Los argumentos después de la ruta son el nombre, la descripción y si el parámetro es obligatorio.

```vela
http.describe(server, "GET", "/orders", "Orders", "Lists the orders.", "Orders", "", "[]", false);
http.contract<List<Text>>(server, "GET", "/orders", 200);
http.describe_query<Text>(server, "GET", "/orders", "customer", "Name of the customer.", false);
http.describe_query<Date>(server, "GET", "/orders", "since", "Orders from this day.", true);
http.describe_query_int(server, "GET", "/orders", "limit", 1, 100, 20);
```

`http.describe_query_int` también documenta el mínimo, el máximo y el valor predeterminado. La descripción no comprueba la petición. Debe hacerlo el manejador.

## Qué ofrece la interfaz {#what-the-ui-provides}
La interfaz está integrada en `Vela.Http.Runtime`. Funciona sin CDN, paquetes npm ni conexión a Internet durante la ejecución.

- Filtra por etiqueta, método, ruta o resumen y expande las operaciones por grupo.
- Modifica los cuerpos rellenados desde el contrato y los parámetros declarados.
- Usa **Try it out** y **Execute** para enviar peticiones al mismo origen.
- Copia comandos `curl` con el token oculto.
- **Authorize** conserva el token solo en la memoria de la página.
- Comprueba el estado y el cuerpo real en **Response**. Vela indenta objetos y arreglos JSON con dos espacios, incluso en los errores HTTP. Conserva los números y las cadenas originales. El texto sin formato permanece intacto y un 204 indica que no hay cuerpo.

El documento se construye a partir de las rutas actuales en orden determinista y devuelve `Cache-Control: no-store`. La interfaz usa una política de seguridad de contenido y `X-Content-Type-Options: nosniff`.

## Autorización Bearer {#bearer-authorization}
Describir una operación con `requires_authorization=true` agrega el esquema HTTP `BearerAuth` y el requisito a la operación. Comprueba las credenciales en el manejador que recibe las cabeceras.

```vela
http.post_with_headers(server, "/orders", fn(body: Text, headers: Text) -> Text {
    // Check the Authorization header here before trusting the body.
    return body;
});
```

El [ejemplo REST](/es/examples/rest-api) incluye la comprobación completa.

## Rutas reservadas y ciclo de vida {#reserved-paths-and-lifecycle}
Swagger reserva las rutas GET `/swagger`, `/swagger/`, `/swagger/index.html` y `/swagger/v1/swagger.json`. El registro de una ruta en conflicto y la activación tardía fallan. Las descripciones pueden actualizarse después del arranque. Configura las rutas y activa Swagger antes de iniciar el servidor.

## Producción {#production-notes}
Desactiva Swagger, restringe el acceso de red o utiliza un proxy inverso autenticado según tu entorno. Configura TLS para el tráfico público. Mantén credenciales, datos personales y cargas reales fuera de los ejemplos.

Prueba [api-swagger.vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/master/examples/api-swagger.vela) con puerto temporal o [la API de tareas](/es/overview/tareas) de forma interactiva.
