# vela.core.date

Calendar dates without a time.

```vela
include vela.core.date as date;

fn main() -> Void {
    let today = date.today("America/Mexico_City");
    print(date.to_text(date.add_months(today, 1)));
    print(date.days_between(today, date.from_parts(2030, 1, 1)));
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.12.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `date.parse(Text) -> Option<Date>` |
| `date.add_days(Date, Int) -> Date` |
| `date.to_text(Date) -> Text` |
| `date.today(Text) -> Date` |
| `date.from_parts(Int, Int, Int) -> Date` |
| `date.year(Date) -> Int` |
| `date.month(Date) -> Int` |
| `date.day(Date) -> Int` |
| `date.weekday(Date) -> Int` |
| `date.add_months(Date, Int) -> Date` |
| `date.days_between(Date, Date) -> Int` |

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/guides/date-and-time.html).
