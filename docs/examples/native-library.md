---
title: Native library + C caller
description: Build a Vela shared library and call it from C through the generated header.
---

# Native library + C caller

From `examples/packages/vela-math`. A `library` package exports
`public ffi fn` functions through the versioned Vela ABI.

## The library

```vela
include vela.core;

public ffi fn add(left: Int, right: Int) -> Int {
    return left + right;
}

public ffi fn label() -> Text {
    return "vela.math";
}
```

```toml
[package]
name = "vela.math"
version = "0.1.0"
kind = "library"
```

```powershell
vela build . --lib
```

The output directory contains the shared library (`vela_math.dll`,
`libvela_math.so`, or `.dylib` by target), the generated C11 header, and the
ABI manifest describing every export and its ABI version.

## The C caller

Scalar exports are plain C calls. `Text`, `Decimal`, `Array<T>`, and
`Option<T>` results use the status/result-pointer protocol from the header:
pass an out pointer, check the returned status, then read (and free through
the header's helpers where applicable).

```c
#include "vela_math.h"
#include <stdio.h>

int main(void) {
    printf("%lld\n", (long long)add(40, 2));
    return 0;
}
```

Output: `42`.

Bounds-checked `VelaAbiCodec` payloads back the buffer types: truncated or
trailing-garbage inputs are rejected with an error status instead of being
read. See [native interop](/guides/native-interop) for the ABI version
rules, and `examples/packages/vela-cli-app` for consuming the same library
from another Vela package.

Next: [debug a stopped program](/examples/debug-session).
