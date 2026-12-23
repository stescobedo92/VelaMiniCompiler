---
title: Date and time
description: Work with exact moments, time zones and calendar dates, and store them in JSON and databases.
---

# Date and time

Vela has two types. An `Instant` is an exact moment, the same in every country. A `Date` is a day of the calendar, without a clock.

| Use | Type | Example |
| --- | --- | --- |
| When something happened, or when it starts | `Instant` | A payment, a log line, the start of a meeting |
| A day that is the same for everybody | `Date` | A birthday, the date of an invoice |

::: info Since Vela 0.9.0
The type `Instant`, `date.today` and the other functions of this page need Vela 0.9.0 or later. `date.parse`, `date.add_days` and `date.to_text` already existed.
:::

## Run a complete program {#example}

```powershell
vela run examples/date-and-time.vela
```

<<< @/../examples/date-and-time.vela{vela}

```text
2026-12-23T16:00:00Z
2026-12-23 10:00 -06:00
23 December 2026, 17:00
True
5400
2027-02-28
39
7
{"title":"Planning","starts_at":"2026-12-23T16:00:00Z","invoice_date":"2027-01-31"}
True
False
that time zone does not exist
```

## Instants {#instants}

`time.now()` gives the current moment. `time.parse(text)` reads ISO 8601, such as `2026-12-23T10:00:00-06:00` or `2026-12-23T16:00:00Z`. The text needs `Z` or an offset: without one it does not say which moment it is, and `parse` gives nothing.

`print` and `time.to_text` always write UTC, with `Z` at the end.

- Compare two instants with `<`, `<=`, `>`, `>=`, `==` and `!=`. An instant can also be the key of a map and the element of a sorted collection.
- `time.add_milliseconds`, `time.add_seconds` and `time.add_days` give another instant. The number can be negative. `add_days` adds exactly 24 hours for each day, so the clock of a country that changes its hour that day shows a different hour.
- `time.seconds_between(start, end)` and `time.milliseconds_between(start, end)` are positive when `end` is later.
- `time.from_unix_milliseconds` and `time.to_unix_milliseconds` exchange instants with other systems.

An instant has a precision of one microsecond, the same as PostgreSQL, so a value that comes back from the database is equal to the one that you stored. The years go from 1 to 9999. An operation that leaves them raises `VelaOverflowException`.

## Time zones {#zones}

A server usually runs in UTC and your computer does not. For this reason no function uses the zone of the computer: you always write it.

```vela
print(time.format(time.now(), "yyyy-MM-dd HH:mm", "America/Mexico_City"));
print(date.to_text(date.today("Europe/Madrid")));
```

Use the IANA names, such as `America/Mexico_City`, or `UTC`. They work on Windows, Linux and macOS, also in native programs. A name that does not exist raises `VelaFormatException`.

| Pattern | Result |
| --- | --- |
| `yyyy`, `MM`, `dd` | Year, month and day |
| `HH`, `mm`, `ss`, `fff` | Hour from 00 to 23, minute, second and milliseconds |
| `MMMM`, `dddd` | Name of the month and of the day, in English |
| `zzz` | Offset, such as `-06:00` |
| `'text'` | The text between the quotation marks |

- A small Linux container can lack the time zones. Install the package `tzdata`.
- Windows needs Windows 10 version 1709, Windows Server 2019 or later. It knows the rules of recent years, so a moment of several decades ago can show another hour than on Linux.

## Dates {#dates}

| Function | Result |
| --- | --- |
| `date.today(zone)` | The day in that zone now |
| `date.from_parts(year, month, day)` | A date. A day that does not exist raises `VelaFormatException` |
| `date.parse(text)`, `date.to_text(value)` | From and to `yyyy-MM-dd` |
| `date.year`, `date.month`, `date.day` | The parts as numbers |
| `date.weekday(value)` | From 1, Monday, to 7, Sunday, as in ISO 8601 |
| `date.add_days(value, count)`, `date.add_months(value, count)` | Another date. One month after 31 January is the last day of February |
| `date.days_between(start, end)` | The number of days, positive when `end` is later |

Dates also compare with `<` and `==`. Use `date.to_text` to print one.

This gives the day of an instant in a zone:

```vela
let day = date.parse(time.format(moment, "yyyy-MM-dd", "America/Mexico_City")).value;
```

## JSON and databases {#data}

An `Instant` can be the field of a record in JSON, in YAML and in a typed query.

| Place | Written as |
| --- | --- |
| JSON and YAML | Text, such as `"2026-12-23T16:00:00Z"` |
| PostgreSQL and DuckDB | `TIMESTAMPTZ` |
| SQLite | `TEXT`, always with six decimals, so that the order of the text is the order of the time |

- A column `TIMESTAMP` without time zone does not say which moment it is. Reading it as an `Instant` raises a failure. Use `TIMESTAMPTZ`.
- `CURRENT_TIMESTAMP` of SQLite has no zone either. Write the value from the program, or use this default:

```sql
CREATE TABLE visit (
    starts_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%f000Z', 'now'))
);
```

## Measure elapsed time {#elapsed}

The clock of a computer can move back when it is corrected. To know how long something takes, use `time.monotonic_ticks`, which never does:

```vela
let start = time.monotonic_ticks();
work();
print(time.elapsed_milliseconds(start, time.monotonic_ticks()));
```

For something short, `time.elapsed_microseconds` gives the same time in millionths of a second.
