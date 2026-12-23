# vela.core.time

The current time and measurements of elapsed time.

```vela
include vela.core.time as time;

fn main() -> Void {
    let start = time.monotonic_ticks();
    print(time.utc_unix_milliseconds());
    print(time.elapsed_milliseconds(start, time.monotonic_ticks()));
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.8.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `time.utc_unix_milliseconds() -> Long` |
| `time.monotonic_ticks() -> Long` |
| `time.elapsed_milliseconds(Long, Long) -> Long` |

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/examples/files-and-processes.html#message).
