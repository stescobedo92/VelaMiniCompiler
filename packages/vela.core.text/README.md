# vela.core.text

Search, cut and convert text.

```vela
include vela.core.text as text;

fn main() -> Void {
    print(text.trim("  Vela  "));
    let number = text.try_parse_int("42");
    if number.has_value {
        print(number.value + 1);
    }
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.8.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `text.length(Text) -> Int` |
| `text.contains(Text, Text) -> Bool` |
| `text.starts_with(Text, Text) -> Bool` |
| `text.ends_with(Text, Text) -> Bool` |
| `text.trim(Text) -> Text` |
| `text.to_upper_invariant(Text) -> Text` |
| `text.to_lower_invariant(Text) -> Text` |
| `text.from_int(Int) -> Text` |
| `text.from_long(Long) -> Text` |
| `text.from_double(Double) -> Text` |
| `text.from_bool(Bool) -> Text` |
| `text.try_parse_int(Text) -> Option<Int>` |
| `text.try_parse_long(Text) -> Option<Long>` |
| `text.try_parse_double(Text) -> Option<Double>` |
| `text.try_parse_bool(Text) -> Option<Bool>` |
| `text.from_code_point(Int) -> Text` |
| `text.slice(Text, Int, Int) -> Text` |

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/examples/files-and-processes.html#message).
