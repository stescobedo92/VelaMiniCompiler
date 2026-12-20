---
title: Debug a stopped program
description: A full vela-dap session — breakpoint, scopes, variables, and safe evaluation.
---

# Debug a stopped program

Save this program as `demo.vela`:

```vela
include vela.core;

record User {
    name: Text;
    scores: List<Int>;
}

fn main() -> Int {
    let scores: List<Int> = [7, 9];
    let user = User("Ana", scores);
    let total = 16;
    print(user.name);
    return total;
}
```

Launch it through any DAP client configured like the
[debugging guide](/guides/debugging) shows, with a breakpoint on the
`let total = 16;` line. Execution stops **before** that statement runs.

## Inspect

The locals scope at the stop:

| Name | Type | Value |
| --- | --- | --- |
| `scores` | `List<Int>` | `VelaVector<Int32> [7, 9]` (2 indexed children) |
| `user` | `User` | `User { name = Ana, scores = … }` (2 named children) |

Expanding `user` shows `name` = `"Ana"` and its own expandable `scores`.
`total` is absent because its declaration has not executed yet — the
snapshot only ever reports bindings that actually hold values.

## Evaluate (read-only)

| Expression | Result |
| --- | --- |
| `scores[1]` | `9` (`Int`) |
| `user.scores[0]` | `7` (`Int`) |
| `user.name` | `"Ana"` (`Text`) |
| `user.name()` | rejected — calls are never executed |
| `scores[0] + 1` | rejected — operators are never executed |

Continue, and the program prints `Ana` and exits with code 16's low byte
semantics of your shell. Stepping instead of continuing refreshes the
snapshot at every statement, so watches on `user.scores[1]` track the value
as execution advances.

::: tip
Snapshots are bounded (50 children per value, three levels deep, truncated
text) and built lazily only while stopped — a program running at full speed
under the debugger pays for a location check per statement, not for
formatting values nobody asked to see.
:::
