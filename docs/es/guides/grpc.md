---
title: "gRPC"
description: "Crea servicios y clientes gRPC tipados con flujos, plazos, autenticación y TLS."
---

# gRPC

Declara tus mensajes como registros y enumeraciones de Vela y conecta funciones a los métodos. El compilador obtiene el formato Protobuf de esos tipos, así que no tienes que escribir ni compilar un archivo `.proto`. Los programas en otros lenguajes llaman al mismo servicio con [el contrato que imprime Vela](#proto).

::: info Después de Vela 0.7.0
Los métodos tipados necesitan una CLI compilada desde el código actual. La versión 0.7.0 solo admite [métodos que intercambian texto](#text).
:::

## Llamar a un método tipado {#start}

```sh
vela run examples/api-grpc.vela
```

<<< @/../examples/api-grpc.vela

```text
Hello Ada
```

`grpc.unary<HelloRequest, HelloReply>` nombra primero la petición y al final la respuesta. El método es siempre un texto literal `paquete.Servicio/Metodo`.

## Elegir la clase de método {#methods}

| Servidor | Función | Uso |
| --- | --- | --- |
| `grpc.unary<Req, Res>` | `fn(request: Req) -> Res` | Una petición y una respuesta |
| `grpc.server_stream<Req, Res>` | `async fn(request: Req, replies: Channel<Res>) -> Void` | Muchas respuestas, como un aviso de cambios |
| `grpc.client_stream<Req, Res>` | `async fn(requests: Channel<Req>) -> Res` | Muchas peticiones, como una carga de datos |
| `grpc.duplex<Req, Res>` | `async fn(requests: Channel<Req>, replies: Channel<Res>) -> Void` | Ambas direcciones a la vez |

La función también puede:

- recibir un `GrpcCall` como último parámetro
- devolver un error. Usa `Result<Res, GrpcError>` donde la tabla muestra `Res`, y `GrpcError?` donde muestra `Void`.
- ser `async` en un método unario

Lee las peticiones con `await requests.next_async(call.cancellation)`, que no devuelve ningún valor al final del flujo. Envía las respuestas con `await replies.send_async(value, call.cancellation)`, que espera a un cliente lento. Si el cliente se va o vence su plazo, `call.cancellation` detiene las dos.

## Cómo se traducen los tipos {#types}

| Vela | Protobuf |
| --- | --- |
| `Bool`, `Float`, `Double`, `Bytes`, `Text` | `bool`, `float`, `double`, `bytes`, `string` |
| `Int`, `UInt`, `Long` | `int32`, `uint32`, `int64` |
| `Uuid`, `Date`, `Decimal` | `string` |
| `List<T>` | `repeated T` |
| `HashMap<K, V>` con claves `Int`, `UInt`, `Long`, `Bool` o `Text` | `map<K, V>` |
| `T?` | `optional T` |
| `record` | Un mensaje |
| `enum` sin datos | Una enumeración. `Status.InProgress` se llama `STATUS_IN_PROGRESS`. |
| `enum` con un valor como máximo en cada variante | Un mensaje con un `oneof` |

`Page<Order>` se llama `PageOfOrder`. El compilador informa de `VEL3052` si Protobuf no puede representar un tipo o un nombre. También si dos nombres distintos en Vela pasan a ser iguales en Protobuf o en su formato JSON, como `userId` y `user_id`. [`@required` y `@max_length`](../examples/data-formats#yaml) también validan cada mensaje que llega, y uno que no los cumple devuelve `INVALID_ARGUMENT`.

## Mantener la compatibilidad {#numbers}

Protobuf identifica cada campo por su número. Sin `@number`, los campos se numeran desde 1 en el orden del registro, y mover o quitar uno cambia el formato. Escribe los números antes de publicar un servicio.

```vela
record Product {
    @number(1) code: Text;
    @number(3) units: Int;
}
```

- Numera todos los campos del registro o ninguno.
- Añade un campo con un número nuevo cuando quieras. Los programas antiguos lo ignoran.
- No vuelvas a usar el número de un campo eliminado.
- Añade al final las variantes nuevas de una enumeración, porque siempre se numeran en orden. Un programa de Vela que recibe una variante desconocida rechaza el mensaje.

## Ejecutar un servicio completo {#inventory}

El paquete `examples/packages/inventory-grpc` guarda en SQLite las existencias de una tienda. Incluye la consulta y la reserva de un producto, una carga de datos, un aviso de cambios, autenticación, una comprobación de estado y un cliente.

::: code-group

<<< @/../examples/packages/inventory-grpc/src/rpc/service.vela [service.vela]

<<< @/../examples/packages/inventory-grpc/src/rpc/client.vela [client.vela]

<<< @/../examples/packages/inventory-grpc/src/domain/models.vela [models.vela]

<<< @/../examples/packages/inventory-grpc/src/rpc/changes.vela [changes.vela]

<<< @/../examples/packages/inventory-grpc/src/data/store.vela [store.vela]

<<< @/../examples/packages/inventory-grpc/src/main.vela [main.vela]

<<< @/../examples/packages/inventory-grpc/tests/inventory.vela [tests/inventory.vela]

:::

Ejecuta las pruebas y después inicia el servidor desde la carpeta del paquete.

::: code-group

```powershell [PowerShell]
Set-Location examples/packages/inventory-grpc
vela test .
$env:INVENTORY_KEY = "secret"
vela run .
```

```sh [sh]
cd examples/packages/inventory-grpc
vela test .
export INVENTORY_KEY=secret
vela run .
```

:::

En una segunda terminal, define la misma clave y ejecuta `vela run . -- watch coffee`. En una tercera, ejecuta `vela run . -- reserve coffee`. La segunda terminal imprime cada cambio.

```text
Coffee, 1 kg, 20 units
Coffee, 1 kg, 19 units
```

## Llamar a un servicio {#client}

`grpc.connect` prepara un cliente y la primera llamada abre la conexión. Crea un solo cliente y compártelo, porque una conexión transporta muchas llamadas a la vez.

| Función | Resultado |
| --- | --- |
| `grpc.call_async<Req, Res>(client, method, request)` | `Future<Result<Res, GrpcError>>` |
| `grpc.read<Req, Res>(client, method, request)` | Un flujo que envía una petición y lee muchas respuestas |
| `grpc.open<Req, Res>(client, method)` | Un flujo que envía muchas peticiones |

Las tres aceptan `timeout_ms` y `headers`, un `HashMap<Text, Text>`. `call_async` espera 30 segundos como máximo si no lo cambias. Un flujo no tiene plazo si no lo indicas. Con `timeout_ms: 0` la llamada espera sin límite, y un número negativo significa que el plazo ya pasó.

El nombre y el valor de una cabecera usan ASCII. Codifica cualquier otro texto, por ejemplo en Base64. Una cabecera no válida, o que pertenece al protocolo, termina solo su llamada con `INVALID_ARGUMENT`.

| Método del flujo | Uso |
| --- | --- |
| `await stream.send_async(request)` | Devuelve `false` cuando la llamada terminó, porque el servidor ya respondió, se detuvo o no está disponible. Deja de enviar y lee el resultado. |
| `await stream.finish_async()` | Avisa al servidor de que no hay más peticiones |
| `await stream.next_async()` | Devuelve la siguiente respuesta, `ok` sin valor al final, o un error. Comprueba `has_value` antes de leer `value`. |
| `stream.cancel()` | Termina la llamada |

Lee el flujo hasta el final o cancélalo. Si no, la llamada queda abierta.

## Informar de errores {#errors}

`grpc.error(code, message)` crea un error con uno de los [códigos estándar de gRPC](https://grpc.io/docs/guides/status-codes/), como `NOT_FOUND`. El cliente lee `error.code` y `error.message`.

Una excepción en una función llega al cliente solo como `INTERNAL`, sin su mensaje. Usa `grpc.on_error` para registrar el mensaje original en el servidor. También recibe las respuestas que no se pueden enviar, como una con más de 100 mensajes anidados.

El cliente añade algunos errores propios: `UNAVAILABLE` si no encuentra el servidor, `DEADLINE_EXCEEDED` si vence el plazo, `CANCELLED` después de `grpc.close` e `INTERNAL` si no puede leer una respuesta.

## Proteger un servicio público {#security}

```vela
grpc.before(server, fn(call: GrpcCall) -> GrpcError? {
    if crypto.constant_time_equals(grpc.header(call, "authorization"), "Bearer " + key) {
        return none<GrpcError>();
    }
    return some<GrpcError>(grpc.error("UNAUTHENTICATED", "Send a valid key."));
});
```

- `grpc.before` se ejecuta antes de todos los métodos, salvo la comprobación de estado. Usa `grpc.before_async` si la comprobación espera, por ejemplo, a una base de datos. `call.method` y `call.peer` indican el método y la dirección del cliente.
- `grpc.use_tls(server, "server.pfx", password)` cifra la conexión. Sin TLS, cualquiera en la red puede leer los mensajes y las claves.
- Un cliente usa `https://` para exigir TLS. Con un certificado de tu propia autoridad usa `grpc.connect_tls("https://10.0.0.5:8083", "authority.cer")`, que solo confía en ella.
- Un mensaje puede ocupar 4 MiB como máximo. Cámbialo con `grpc.set_max_message(server, bytes)`. Un mensaje con muchísimas partes diminutas llega antes a un límite de memoria.
- Un flujo guarda hasta 16 mensajes para una función o un cliente ocupado, y menos si son grandes. Un mensaje de más de 256 KB en memoria espera solo.
- Tras 30 segundos sin tráfico, el servidor pregunta si el cliente sigue ahí. Si no responde en 20 segundos, cierra la conexión y cancela sus llamadas.

`grpc.health(server)` añade el [servicio de estado estándar](https://grpc.io/docs/guides/health-checking/), que Kubernetes y los balanceadores pueden consultar sin clave. `grpc.set_health(server, "inventory.v1.Inventory", false)` indica que un servicio no está disponible.

## Usar el servicio desde otro lenguaje {#proto}

`grpc.proto(server, "inventory.v1")` devuelve el contrato de un paquete. El ejemplo lo imprime con `vela run . -- --proto`.

```protobuf
syntax = "proto3";

package inventory.v1;

service Inventory {
  rpc Get(ProductCode) returns (Product);
  rpc Reserve(Reservation) returns (Product);
  rpc Receive(stream Product) returns (ImportResult);
  rpc Watch(ProductCode) returns (stream Product);
}
```

Guárdalo como `inventory.proto` y genera un cliente con las herramientas de tu lenguaje. Los comentarios de documentación y `@deprecated` aparecen en el archivo.

## Probar un servicio {#test}

Inicia el servidor en el puerto `0` dentro de la prueba y conecta un cliente al puerto que devuelve `grpc.start`. Las pruebas del inventario usan una base de datos en memoria, así que no necesitan preparación.

## Intercambiar texto {#text}

`grpc.map` y `grpc.client_call` envían texto por un único método compartido, `vela.rpc.VelaRpc/Call`, que recibe el nombre del método y un cuerpo. Los programas escritos para Vela 0.7.0 siguen funcionando. Usa métodos tipados en los servicios nuevos.

<<< @/../src/Vela.Grpc.Runtime/Protos/vela_rpc.proto{text}

## Límites actuales {#pending}

- Vela no lee archivos `.proto`. Para llamar a un servicio existente, declara registros con los mismos números.
- No hay reflexión del servidor, reintentos automáticos, certificados de cliente ni el método `Watch` del servicio de estado.
- No hay `gRPC-Web`, así que un navegador no puede llamar al servicio directamente. Usa [HTTP](./rest) o [GraphQL](./graphql).
