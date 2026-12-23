---
title: Native interop (FFI/ABI)
description: Export Vela functions as a native shared library and call them from C or managed code.
---

# Native interop (FFI/ABI)

[Compile the C and C++ clients and check their results](../examples/native-targets).

Vela supports [persistent callbacks and nested record returns](/overview/next#ffi). Since version 0.8.0, [callbacks exchange records and several threads can call them](/examples/native-targets#callback-records). Review [wire layout and ownership rules](/language/specification#wire) before building a client.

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

## Failures {#failures}

A failure never leaves an exported function that returns `Text`, `Decimal`, `Void`, `Array<T>` or `Option<T>`. The function returns a status: `0` for success, `1` for a wrong argument, `2` for text that is not UTF-8, `6` when the program cancelled the operation, `7` for a timeout and `255` for any other failure. The message stays in the library.

A Vela program that calls the library receives `VelaIoException` for a status other than `0`, or `VelaCancellationException` for `6`.

A function that returns `Bool`, `Int`, `UInt`, `Long`, `Float` or `Double` has no status. A failure inside it ends the process, so catch it before the function returns.

## Consuming Vela from Vela

Cross-package imports accept the same scalar surface without going through a
DLL at compile time: another package's `public ffi fn` is callable through its
include alias while the native library is linked at publish. The
[native library example](/examples/native-library) builds the library above
and calls it from a small C program.
