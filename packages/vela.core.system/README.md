# vela.core.system

Run programs and read their output.

```vela
include vela.core.system as system;

fn main() -> Void {
    print(system.process_id());
    print(system.which("git").has_value);
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.13.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `system.which(Text) -> Option<Text>` |
| `system.process_id() -> Int` |
| `system.temporary_directory() -> Text` |

The guide explains the arguments of these functions: `system.exec`.

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/examples/files-and-processes.html#process).
