# vela.core.parallel

Loops, sums and sorts on all the cores of the processor.

```vela
include vela.core.parallel as parallel;

fn main() -> Void {
    let squares = parallel.map(0..1000, fn(i: Int) -> Int { return i * i; });
    print(parallel.sum(squares, fn(value: Int) -> Int { return value; }));
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.12.0 and no code. Installing it changes nothing in your program. It needs Vela 0.10.0 or later.

## Functions

| Function |
| --- |
| `parallel.for_each(items, fn(T) -> Void) -> Void` |
| `parallel.map(range or Array<T>, fn(T) -> R) -> Array<R>` |
| `parallel.map(List<T>, fn(T) -> R) -> List<R>` |
| `parallel.sum(items, fn(T) -> Number) -> Number` |
| `parallel.reduce(items, R, fn(T) -> R, fn(R, R) -> R) -> R` |
| `parallel.sort(List<T>) -> Void` |
| `parallel.sort(Array<T>) -> Void` |
| `parallel.sort_by(List<T>, fn(T) -> Key) -> Void` |
| `parallel.sort_with(List<T>, fn(T, T) -> Int) -> Void` |
| `parallel.cores() -> Int` |

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/guides/parallel.html).
