---
title: Native interop (FFI/ABI)
description: Export Vela functions as a native shared library and call them from C or managed code.
---

# Native interop (FFI/ABI)

The development checkout adds [persistent callbacks and nested record returns](/overview/next#ffi). Review [wire layout and ownership rules](/language/specification#wire) before building a client.

For the compiler on `master`, see the [development examples and their limits](/overview/development#portable).

A `library` package exports `public ffi fn` functions through a small,
versioned ABI with generated C11 headers (`VelaAbiHeaderWriter`) and a JSON
manifest next to the shared library.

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

## ABI versions

- **v1/v2 — scalars and text.** `Bool`, `Int`, `UInt`, `Long`, `Float`,
  `Double`, `Decimal`, `Text`, and `Void` cross directly; text and decimal
  results use the status/result-pointer protocol.
- **v3 — buffers.** `Array<T>` and `Option<T>` of one scalar type cross as
  bounds-checked `VelaAbiCodec` payloads exposed in C as `vela_buffer`.
  Manifests pick version 3 only when a signature needs it.

Truncated or trailing-garbage payloads are rejected with an error status
instead of being read, and native exports receive buffer results through
pointers so the C header, the Native AOT export, and managed
`LibraryImport` callers all agree on the calling convention.

## Consuming Vela from Vela

Cross-package imports accept the same scalar surface without going through a
DLL at compile time: another package's `public ffi fn` is callable through its
include alias while the native library is linked at publish. The
[native library example](/examples/native-library) builds the library above
and calls it from a small C program.
