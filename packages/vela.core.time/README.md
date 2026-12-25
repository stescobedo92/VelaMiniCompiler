# vela.core.time

Exact moments, time zones and measurements of elapsed time.

```vela
include vela.core.time as time;

fn main() -> Void {
    let now = time.now();
    print(time.format(now, "yyyy-MM-dd HH:mm", "America/Mexico_City"));
    print(now < time.add_days(now, 1));

    let start = time.monotonic_ticks();
    print(time.elapsed_milliseconds(start, time.monotonic_ticks()));
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.13.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `time.utc_unix_milliseconds() -> Long` |
| `time.monotonic_ticks() -> Long` |
| `time.elapsed_milliseconds(Long, Long) -> Long` |
| `time.elapsed_microseconds(Long, Long) -> Long` |
| `time.now() -> Instant` |
| `time.parse(Text) -> Option<Instant>` |
| `time.to_text(Instant) -> Text` |
| `time.format(Instant, Text, Text) -> Text` |
| `time.add_milliseconds(Instant, Long) -> Instant` |
| `time.add_seconds(Instant, Long) -> Instant` |
| `time.add_days(Instant, Long) -> Instant` |
| `time.milliseconds_between(Instant, Instant) -> Long` |
| `time.seconds_between(Instant, Instant) -> Long` |
| `time.from_unix_milliseconds(Long) -> Instant` |
| `time.to_unix_milliseconds(Instant) -> Long` |

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/guides/date-and-time.html).
