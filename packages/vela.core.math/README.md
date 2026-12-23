# vela.core.math

Checked arithmetic functions.

```vela
include vela.core.math as math;

fn main() -> Void {
    print(math.clamp(12, 0, 10));
    print(math.sqrt(2.0));
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.8.1 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `math.abs(T) -> T` |
| `math.min(T, T) -> T` |
| `math.max(T, T) -> T` |
| `math.clamp(T, T, T) -> T` |
| `math.sqrt(Double) -> Double` |
| `math.pow(Double, Double) -> Double` |

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/examples/files-and-processes.html#message).
