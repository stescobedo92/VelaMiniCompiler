# vela.core.json

Read, write and check JSON.

```vela
include vela.core.json as json;

record Point {
    x: Int;
    y: Int;
}

fn main() -> Void {
    let text = json.serialize(Point(1, 2));
    let point = json.deserialize<Point>(text);
    if point.has_value {
        print(point.value.y);
    }
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.14.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `json.each(Text, fn(Text) -> Bool) -> Int` |
| `json.is_valid(Text) -> Bool` |
| `json.quote(Text) -> Text` |
| `json.compact(Text) -> Text` |
| `json.pretty(Text) -> Text` |
| `json.try_get_text(Text, Text) -> Option<Text>` |
| `json.try_get_int(Text, Text) -> Option<Int>` |
| `json.try_get_bool(Text, Text) -> Option<Bool>` |

The guide explains the arguments of these functions: `json.serialize`, `json.deserialize`, `json.read`, `json.read_partial`.

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/examples/data-formats.html).
