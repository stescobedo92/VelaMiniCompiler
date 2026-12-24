# vela.core.bytes

Binary data: text, hexadecimal, Base64 and slices.

```vela
include vela.core.bytes as bytes;

fn main() -> Void {
    let data = bytes.encode("café");
    print(bytes.length(data));
    print(bytes.hex(bytes.slice(data, 0, 3)));
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.10.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `bytes.encode(Text) -> Bytes` |
| `bytes.hex(Bytes) -> Text` |
| `bytes.from_hex(Text) -> Option<Bytes>` |
| `bytes.decode(Bytes) -> Option<Text>` |
| `bytes.slice(Bytes, Int, Int) -> Bytes` |
| `bytes.length(Bytes) -> Int` |
| `bytes.get(Bytes, Int) -> Int` |
| `bytes.concat(Bytes, Bytes) -> Bytes` |
| `bytes.to_base64(Bytes) -> Text` |
| `bytes.from_base64(Text) -> Option<Bytes>` |
| `bytes.to_base64_url(Bytes) -> Text` |
| `bytes.from_base64_url(Text) -> Option<Bytes>` |

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/examples/data-formats.html#streams).
