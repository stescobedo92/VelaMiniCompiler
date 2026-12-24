# vela.core.text

Search, cut, join and convert text.

```vela
include vela.core.text as text;

fn main() -> Void {
    print(text.trim("  Vela  "));
    print(text.try_parse_int("42").value_or(0) + 1);
    let names = text.split("Eva,Ana", ",");
    names.sort();
    print(text.join(names, " and "));
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.12.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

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
| `text.code_at(Text, Int) -> Int` |
| `text.index_of(Text, Text) -> Option<Int>` |
| `text.last_index_of(Text, Text) -> Option<Int>` |
| `text.split(Text, Text) -> List<Text>` |
| `text.lines(Text) -> List<Text>` |
| `text.join(List<Text>, Text) -> Text` |
| `text.replace(Text, Text, Text) -> Text` |
| `text.repeat(Text, Int) -> Text` |
| `text.pad_left(Text, Int, Text) -> Text` |
| `text.pad_left(Text, Int) -> Text` |
| `text.pad_right(Text, Int, Text) -> Text` |
| `text.pad_right(Text, Int) -> Text` |
| `text.trim_start(Text) -> Text` |
| `text.trim_end(Text) -> Text` |
| `text.from_decimal(Decimal) -> Text` |
| `text.try_parse_decimal(Text) -> Option<Decimal>` |
| `text.format_decimal(Decimal, Int) -> Text` |
| `text.format_double(Double, Int) -> Text` |
| `text.builder() -> TextBuilder` |

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/guides/text-and-numbers.html).
