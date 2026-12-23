---
title: "HTTP, GraphQL, gRPC y TCP"
description: "Ejecuta clientes y servidores locales en un solo proceso, resuelve dependencias y compara formatos de respuesta."
---

# HTTP, GraphQL, gRPC y TCP

Empieza en la [raíz del repositorio](./#setup). Los cuatro primeros servidores usan `127.0.0.1` con el puerto `0`. El sistema elige un puerto disponible, el cliente envía su petición y el programa detiene el servidor. Todo se ejecuta en una terminal.

## Consultar el estado y devolver un cuerpo JSON {#http}

~~~sh
vela run examples/api-rest.vela
vela run examples/api-swagger.vela
~~~

::: code-group

<<< @/../examples/api-rest.vela [api-rest.vela]

<<< @/../examples/api-swagger.vela [api-swagger.vela]

:::

El primer programa imprime dos respuestas en orden. Cambia el valor del cuerpo de POST y comprueba que la respuesta de estado siga igual.

~~~json
{"ok":true}
~~~

~~~json
{"n":7}
~~~

El programa de Swagger descarga el documento OpenAPI y la interfaz local e imprime dos longitudes mayores que cero. La anotación de `/orders` describe el requisito de un token Bearer. El manejador solo devuelve el cuerpo. Para exigir autorización usa [las políticas de petición](./http-pipeline). Para mantener Swagger abierto, inicia la [API de tareas](../overview/tareas) y ejecuta `GET /tareas` después de crear una tarea.

## Comparar GraphQL y gRPC unario {#rpc}

~~~sh
vela run examples/api-graphql.vela
vela run examples/api-grpc.vela
~~~

::: code-group

<<< @/../examples/api-graphql.vela [api-graphql.vela]

<<< @/../examples/api-grpc.vela [api-grpc.vela]

:::

| Transporte | Petición | Respuesta |
| --- | --- | --- |
| GraphQL | `POST /graphql` ∙ `{"query":"{ orders(status: Open) { id note } }"}` | `{"data":{"orders":[{"id":1,"note":"Call first"}]}}` |
| gRPC | `hello.Greeter/SayHello` ∙ `Ada` | `{"message":"Hello Ada"}` |

El programa de GraphQL necesita una CLI compilada desde el código actual. Su esquema sale de los registros y enumeraciones, y el cliente elige los campos. Continúa con [una API GraphQL completa](../guides/graphql#books). El [adaptador gRPC](../guides/grpc) dirige los campos de texto `method` y `body` a través de una única llamada unaria compartida. Para invocarla desde otro lenguaje genera un cliente con el protocolo siguiente. Si la función gRPC acepta entradas externas, serializa la respuesta para que el texto quede correctamente escapado.

<<< @/../src/Vela.Grpc.Runtime/Protos/vela_rpc.proto{text}

## Resolver servicios dentro de un ámbito {#di}

~~~sh
vela run examples/dependency-injection.vela
~~~

<<< @/../examples/dependency-injection.vela

~~~text
Welcome
[2026-01-01] Hello, Ada!
True
~~~

El texto con clave aporta el encabezado. El servicio de saludo transitorio usa un reloj singleton. Las dos resoluciones de `RequestContext` comparten el ámbito y la comparación da verdadero. Libera el ámbito antes que el proveedor. Consulta [cómo construye la API su repositorio](../overview/tareas#inyeccion-de-dependencias-y-arranque) y las [opciones de registro](../guides/dependency-injection).

## Conectar a un servicio TCP local {#tcp}

Comprueba primero ambos clientes. Cada uno espera un servidor distinto. Esta utilidad de Python 3 atiende una conexión de eco local y luego termina. El puerto local 7007 debe estar libre.

~~~sh
vela check examples/tcp-echo-client.vela
vela check examples/packages/vela-http-app
~~~

Guarda el código como `echo.py` y ejecuta `python echo.py` en una terminal. Ejecuta `vela run examples/tcp-echo-client.vela` en otra.

~~~python
import socket

with socket.create_server(("127.0.0.1", 7007)) as server:
    server.settimeout(90)
    conn, _ = server.accept()
    with conn:
        conn.settimeout(5)
        payload = bytearray()
        while len(payload) < 16:
            chunk = conn.recv(16 - len(payload))
            if not chunk:
                raise EOFError("incomplete message")
            payload.extend(chunk)
        print(payload.decode("ascii"))
        conn.sendall(payload)
~~~

::: code-group

<<< @/../examples/tcp-echo-client.vela [tcp-echo-client.vela]

<<< @/../examples/packages/vela-http-app/vela.toml [vela.toml]

<<< @/../examples/packages/vela-http-app/src/main.vela [main.vela]

:::

Compara el texto hexadecimal aleatorio en ambos extremos. La demostración de Vela hace una sola lectura. Un protocolo TCP general debe manejar lecturas parciales. La tercera pestaña usa otro destino, un `GET /health` sin cifrar en el puerto `8080`. Ejecuta `vela run examples/packages/vela-http-app` solo con tu propio servicio HTTP local en ese puerto. Para HTTPS y respuestas detalladas usa el [cliente HTTP principal](../guides/rest).
