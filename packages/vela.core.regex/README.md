# vela.core.regex

Regular expressions with a time limit.

```vela
include vela.core.regex as regex;

fn main() -> Void {
    let result = regex.matches("INV-42", "^INV-[0-9]+$");
    print(result.has_value && result.value);
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.13.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `regex.matches(Text, Text) -> Option<Bool>` |

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/examples/data-formats.html#streams).
