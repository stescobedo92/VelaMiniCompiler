# vela.core.uuid

Create and read unique identifiers.

```vela
include vela.core.uuid as uuid;

fn main() -> Void {
    print(uuid.to_text(uuid.generate()));
    print(uuid.parse("not an identifier").has_value);
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.12.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `uuid.generate() -> Uuid` |
| `uuid.parse(Text) -> Option<Uuid>` |
| `uuid.to_text(Uuid) -> Text` |

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/examples/data-formats.html#streams).
