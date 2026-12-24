# vela.core.grpc

Typed gRPC services and clients from records and enums.

```vela
include vela.core.grpc as grpc;

record Question {
    text: Text;
}

record Answer {
    text: Text;
}

fn reply(question: Question) -> Answer {
    return Answer("You said " + question.text);
}

fn main() -> Void {
    let server = grpc.create_server("127.0.0.1", 0);
    grpc.unary<Question, Answer>(server, "demo.v1.Echo/Say", reply);
    print(grpc.proto(server, "demo.v1"));
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.12.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `grpc.create_server(Text, Int) -> GrpcServer` |
| `grpc.before(GrpcServer, fn(GrpcCall) -> Option<GrpcError>) -> Void` |
| `grpc.before_async(GrpcServer, fn(GrpcCall) -> Future<Option<GrpcError>>) -> Void` |
| `grpc.use_tls(GrpcServer, Text, Text) -> Void` |
| `grpc.set_max_message(GrpcServer, Int) -> Void` |
| `grpc.on_error(GrpcServer, fn(Text, Text) -> Void) -> Void` |
| `grpc.health(GrpcServer) -> Void` |
| `grpc.set_health(GrpcServer, Text, Bool) -> Void` |
| `grpc.proto(GrpcServer, Text) -> Text` |
| `grpc.start(GrpcServer) -> Int` |
| `grpc.run(GrpcServer) -> Int` |
| `grpc.stop(GrpcServer) -> Void` |
| `grpc.header(GrpcCall, Text) -> Text` |
| `grpc.trailer(GrpcCall, Text, Text) -> Void` |
| `grpc.connect(Text) -> GrpcClient` |
| `grpc.connect_tls(Text, Text) -> GrpcClient` |
| `grpc.close(GrpcClient) -> Void` |
| `grpc.client_call(Text, Int, Text, Text) -> Text` |

The guide explains the arguments of these functions: `grpc.map`, `grpc.unary`, `grpc.server_stream`, `grpc.client_stream`, `grpc.duplex`, `grpc.error`, `grpc.call_async`, `grpc.read`, `grpc.open`.

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/guides/grpc.html).
