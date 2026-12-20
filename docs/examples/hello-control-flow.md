---
title: Hello and control flow
description: Your first program, then loops with break/continue, switch, and recursion.
---

# Hello and control flow

Distilled from `examples/hello.vela`, `examples/control-flow.vela`, and
`examples/factorial.vela`.

## Hello

```vela
include vela.core;

fn main() -> Int {
    let message: Text = "Hello, Vela!";
    print(message);
    return 0;
}
```

```powershell
vela run hello.vela
```

Output: `Hello, Vela!`

## Loops, `break`, `continue`, and `switch`

```vela
include vela.core;

fn main() -> Int {
    var index: Int = 0;
    var total: Int = 0;

    while index < 10 {
        index = index + 1;
        if index == 3 {
            continue;
        }
        if index == 8 {
            break;
        }
        total = total + index;
    }

    switch total {
        case 25 {
            print("loop completed with expected total");
        }
        case 0 {
            print("no values processed");
        }
        default {
            print("unexpected total");
        }
    }

    print(total);
    return 0;
}
```

Output: `loop completed with expected total` then `25`.

## Recursion with a checked precondition

```vela
include vela.core;

fn factorial(value: Int) -> Int {
    assert value >= 0, "factorial requires a non-negative Int";
    if value == 0 {
        return 1;
    } else {
        return value * factorial(value - 1);
    }
}

fn main() -> Int {
    print(factorial(10));
    return 0;
}
```

Output: `3628800`. Arithmetic is checked: pass a value whose factorial
overflows `Int` and the program stops with a source-located error instead of
wrapping silently.

Next: [records, enums and match](/examples/records-enums-match).
