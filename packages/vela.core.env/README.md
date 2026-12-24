# vela.core.env

Environment variables, arguments and the current directory.

```vela
include vela.core.env as env;

fn main() -> Void {
    print(env.get_or("APP_MODE", "development"));
    print(env.argument_count());
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.12.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `env.get(Text) -> Option<Text>` |
| `env.get_or(Text, Text) -> Text` |
| `env.argument_count() -> Int` |
| `env.argument(Int) -> Option<Text>` |
| `env.current_directory() -> Text` |

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/examples/files-and-processes.html#message).
