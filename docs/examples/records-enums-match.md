---
title: Records, enums and match
description: Records, enums with data, and exhaustive matching over Option and Result.
---

# Records, enums and match

Distilled from `examples/destructuring.vela` and
`examples/match-option-result.vela`.

## Records and destructuring

```vela
record ServerConfig {
    host: Text;
    port: Int;
}

fn main() -> Void {
    let (name, workers) = ("api", 8);
    print(name);
    print(workers);

    let config = ServerConfig("localhost", 8080);
    let ServerConfig { host, port } = config;
    print(host);
    print(port);
}
```

Output: `api`, `8`, `localhost`, `8080`.

## Copies with other values {#copies}

The `examples/record-updates.vela` program applies events to a record. `with` returns a copy, and the first record does not change.

<<< @/../examples/record-updates.vela

Output: `Ada 1 London`, `Ada 6 Paris`, `pack`, `2 pay send`. This program needs a CLI built after version 0.7.0.

## Enums with data

```vela
enum Shape {
    Circle(radius: Double),
    Rect(width: Double, height: Double),
    Empty,
}

fn area(shape: Shape) -> Double {
    return match shape {
        case Circle(r) => 3.14159 * r * r,
        case Rect(w, h) => w * h,
        case Empty => 0.0,
    };
}
```

`match` is exhaustive: delete the `Empty` arm and the program no longer
compiles.

## `Option` and `Result`

```vela
fn print_optional(value: Option<Int>) -> Void {
    match value {
        case Some(number) { print(number); }
        case None { print("missing"); }
    }
}

fn print_result(result: Result<Int, Text>) -> Void {
    match result {
        case Ok(value) { print(value); }
        case Err(error) { print("error: " + error); }
    }
}

fn main() -> Void {
    print_optional(some<Int>(21));
    print_optional(none<Int>());
    print_result(ok<Int, Text>(42));
    print_result(err<Int, Text>("not available"));
}
```

Output: `21`, `missing`, `42`, `error: not available`. Both also print
readably for debugging: `Some(21)`, `None`, `Ok(42)`, `Err(not available)`.

Next: [a JSON file report](/examples/json-file-report).
