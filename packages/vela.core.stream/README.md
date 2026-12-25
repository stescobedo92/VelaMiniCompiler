# vela.core.stream

Read and write binary streams in memory or in files.

```vela
include vela.core.stream as stream;
include vela.core.bytes as bytes;

fn main() -> Void {
    let memory = stream.memory();
    defer stream.close(memory);
    stream.write(memory, bytes.encode("hello"));
    stream.rewind(memory);
    print(bytes.length(stream.read(memory, 16)));
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.13.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `stream.move(ByteStream) -> ByteStream` |
| `stream.borrow(ByteStream) -> ByteStream` |
| `stream.borrow_mut(ByteStream) -> ByteStream` |
| `stream.length(ByteStream) -> Long` |
| `stream.memory() -> ByteStream` |
| `stream.open_read(Text) -> ByteStream` |
| `stream.create(Text) -> ByteStream` |
| `stream.read(ByteStream, Int) -> Bytes` |
| `stream.write(ByteStream, Bytes) -> Void` |
| `stream.read_async(ByteStream, Int, Cancellation) -> Future<Bytes>` |
| `stream.write_async(ByteStream, Bytes, Cancellation) -> Future<Void>` |
| `stream.rewind(ByteStream) -> Void` |
| `stream.close(ByteStream) -> Void` |

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/examples/data-formats.html#streams).
