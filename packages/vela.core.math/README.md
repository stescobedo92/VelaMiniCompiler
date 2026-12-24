# vela.core.math

Rounding, roots, logarithms and trigonometry with checked results.

```vela
include vela.core.math as math;

fn main() -> Void {
    print(math.clamp(12, 0, 10));
    print(math.round(2.345m, 2));
    print(math.sqrt(2.0));
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.12.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `math.abs(T) -> T` |
| `math.min(T, T) -> T` |
| `math.max(T, T) -> T` |
| `math.clamp(T, T, T) -> T` |
| `math.sqrt(Double) -> Double` |
| `math.pow(Double, Double) -> Double` |
| `math.round(T) -> T` |
| `math.round(T, Int) -> T` |
| `math.round_even(T) -> T` |
| `math.round_even(T, Int) -> T` |
| `math.floor(T) -> T` |
| `math.ceil(T) -> T` |
| `math.truncate(T) -> T` |
| `math.sin(Double) -> Double` |
| `math.cos(Double) -> Double` |
| `math.tan(Double) -> Double` |
| `math.asin(Double) -> Double` |
| `math.acos(Double) -> Double` |
| `math.atan(Double) -> Double` |
| `math.atan2(Double, Double) -> Double` |
| `math.exp(Double) -> Double` |
| `math.log(Double) -> Double` |
| `math.log2(Double) -> Double` |
| `math.log10(Double) -> Double` |
| `math.pi() -> Double` |

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/guides/text-and-numbers.html#rounding).
