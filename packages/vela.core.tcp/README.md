# vela.core.tcp

TCP connections, with cancellation.

```vela
include vela.core.tcp as tcp;

fn main() -> Void {
    let connection = tcp.connect("127.0.0.1", 7000, 1000);
    defer tcp.close(connection);
    tcp.send_text(connection, "ping");
    print(tcp.receive_text(connection, 1024));
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.10.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `tcp.connect(Text, Int, Int) -> TcpConnection` |
| `tcp.connect_async(Text, Int, Int, Cancellation) -> Future<TcpConnection>` |
| `tcp.send_text(TcpConnection, Text) -> Void` |
| `tcp.send_text_async(TcpConnection, Text, Cancellation) -> Future<Void>` |
| `tcp.receive_text(TcpConnection, Int) -> Text` |
| `tcp.receive_text_async(TcpConnection, Int, Cancellation) -> Future<Text>` |
| `tcp.close(TcpConnection) -> Void` |

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/examples/network-services.html#tcp).
