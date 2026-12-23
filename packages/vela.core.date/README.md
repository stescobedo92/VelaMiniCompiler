# vela.core.date

Calendar dates without a time.

```vela
include vela.core.date as date;

fn main() -> Void {
    let start = date.parse("2028-02-28");
    if start.has_value {
        print(date.to_text(date.add_days(start.value, 1)));
    }
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.8.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `date.parse(Text) -> Option<Date>` |
| `date.add_days(Date, Int) -> Date` |
| `date.to_text(Date) -> Text` |

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/examples/data-formats.html#streams).
