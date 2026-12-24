# vela.core.simd

Fast sums and dot products of bytes.

```vela
include vela.core.simd as simd;
include vela.core.bytes as bytes;

fn main() -> Void {
    print(simd.sum_bytes(bytes.encode("1234")));
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.10.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `simd.sum_bytes(Bytes) -> Long` |
| `simd.dot_bytes(Bytes, Bytes) -> Long` |

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/examples/data-formats.html#streams).
