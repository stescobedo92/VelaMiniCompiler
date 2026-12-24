# vela.core.console

Read lines and passwords, and write to standard output and standard error.

```vela
include vela.core.console as console;

fn main() -> Void {
    let name = console.read_line("Name: ");
    if name.has_value {
        console.write_line($"Hello, {name.value}");
    }
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.12.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `console.write(Text) -> Void` |
| `console.write_line(Text) -> Void` |
| `console.write_error(Text) -> Void` |
| `console.write_error_line(Text) -> Void` |
| `console.is_output_redirected() -> Bool` |
| `console.supports_color() -> Bool` |
| `console.read_line(Text) -> Option<Text>` |
| `console.read_password(Text) -> Option<Text>` |
| `console.read_all() -> Text` |

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/reference/core-modules.html#console).
