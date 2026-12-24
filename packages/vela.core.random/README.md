# vela.core.random

Random numbers. Use vela.core.crypto for secrets.

```vela
include vela.core.random as random;

fn main() -> Void {
    print(random.next_int(1, 7));
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.10.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `random.next_int(Int, Int) -> Int` |
| `random.next_double() -> Double` |

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/examples/files-and-processes.html#message).
