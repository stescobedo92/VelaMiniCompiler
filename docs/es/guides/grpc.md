---
title: "gRPC"
description: "Asocia nombres de métodos con funciones sobre HTTP/2."
---

# gRPC

[Ejecuta el cliente unario y consulta el contrato Protobuf](../examples/network-services#rpc).

`vela.core.grpc` sirve gRPC sobre HTTP/2 con el servicio compartido `vela.rpc.VelaRpc`. Cada nombre de método completo se asocia a una función que recibe y devuelve `Text`.

```vela
include vela.core.grpc as grpc;
include vela.core.console as console;

fn main() -> Int {
    let server = grpc.create_server("127.0.0.1", 0);
    grpc.map(server, "hello.Greeter/SayHello", fn(request: Text) -> Text {
        return "{\"message\":\"Hello " + request + "\"}";
    });
    let port = grpc.start(server);
    console.write_line(
        grpc.client_call("127.0.0.1", port, "hello.Greeter/SayHello", "Ada")
    );
    grpc.stop(server);
    return 0;
}
```

Para clientes externos usa `src/Vela.Grpc.Runtime/Protos/vela_rpc.proto`. El método `Call` recibe `method` y `body`.
