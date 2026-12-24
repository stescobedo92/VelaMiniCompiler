# vela.core.simd

Compute four numbers at a time in images, statistics and simulations.

```vela
include vela.core.simd as simd;

fn main() -> Void {
    let prices = simd.of(10.0, 20.0, 30.0, 40.0);
    print(simd.sum(prices * 1.16 + 5.0));
    print(simd.largest([3.5, 8.0, 1.25]).value);
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.11.0 and no code. Installing it changes nothing in your program. It needs Vela 0.11.0 or later.

## Functions

| Function |
| --- |
| `simd.of(Double, Double, Double, Double) -> Double4` |
| `simd.repeat(Double) -> Double4` |
| `simd.read(Array<Double>, Int) -> Double4` |
| `simd.read(List<Double>, Int) -> Double4` |
| `simd.write(Array<Double>, Int, Double4) -> Void` |
| `simd.write(List<Double>, Int, Double4) -> Void` |
| `simd.get(Double4, Int) -> Double` |
| `simd.sum(Double4) -> Double` |
| `simd.sum(Array<Double>) -> Double` |
| `simd.sum(List<Double>) -> Double` |
| `simd.dot(Double4, Double4) -> Double` |
| `simd.dot(Array<Double>, Array<Double>) -> Double` |
| `simd.dot(List<Double>, List<Double>) -> Double` |
| `simd.min(Double4, Double4) -> Double4` |
| `simd.max(Double4, Double4) -> Double4` |
| `simd.abs(Double4) -> Double4` |
| `simd.sqrt(Double4) -> Double4` |
| `simd.floor(Double4) -> Double4` |
| `simd.less(Double4, Double4) -> Mask4` |
| `simd.less_or_equal(Double4, Double4) -> Mask4` |
| `simd.equal(Double4, Double4) -> Mask4` |
| `simd.select(Mask4, Double4, Double4) -> Double4` |
| `simd.any(Mask4) -> Bool` |
| `simd.all(Mask4) -> Bool` |
| `simd.count(Mask4) -> Int` |
| `simd.smallest(Array<Double>) -> Option<Double>` |
| `simd.smallest(List<Double>) -> Option<Double>` |
| `simd.largest(Array<Double>) -> Option<Double>` |
| `simd.largest(List<Double>) -> Option<Double>` |
| `simd.sum_bytes(Bytes) -> Long` |
| `simd.dot_bytes(Bytes, Bytes) -> Long` |

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/guides/simd.html).
