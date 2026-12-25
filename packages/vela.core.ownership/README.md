# vela.core.ownership

Move a resource and lend it for a limited time.

```vela
include vela.core.ownership as ownership;

record Snapshot {
    units: Int;
}

fn main() -> Void {
    let snapshot = ownership.own(Snapshot(7));
    let view = ownership.borrow(snapshot);
    print(view.units);
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.13.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `ownership.own(T) -> T` |
| `ownership.move(T) -> T` |
| `ownership.borrow(T) -> T` |
| `ownership.borrow_mut(T) -> T` |

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/examples/native-targets.html#ownership).
