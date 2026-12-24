# vela.core.encoding

Base64, hexadecimal, URL and HTML text.

```vela
include vela.core.encoding as encoding;

fn main() -> Void {
    print(encoding.base64_encode("hello"));
    print(encoding.url_encode("café & té"));
    print(encoding.html_encode("<b>hello</b>"));
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.11.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `encoding.utf8_byte_count(Text) -> Int` |
| `encoding.hex_encode(Text) -> Text` |
| `encoding.base64_encode(Text) -> Text` |
| `encoding.hex_decode(Text) -> Text` |
| `encoding.base64_decode(Text) -> Text` |
| `encoding.url_encode(Text) -> Text` |
| `encoding.url_decode(Text) -> Text` |
| `encoding.html_encode(Text) -> Text` |

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/reference/core-modules.html#encoding).
