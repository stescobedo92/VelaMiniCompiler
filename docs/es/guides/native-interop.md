---
title: "Interoperabilidad nativa (FFI/ABI)"
description: "Genera bibliotecas compartidas con manifiesto JSON y cabeceras C11."
---

# Interoperabilidad nativa (FFI/ABI)

[Compila los clientes C y C++ y comprueba sus resultados](../examples/native-targets).

Vela admite [callbacks persistentes y registros de retorno anidados](/es/overview/next#ffi). Desde la versión 0.8.0, [los callbacks intercambian registros y admiten llamadas de varios hilos](/es/examples/native-targets#callback-records). Consulta [la disposición binaria y las reglas de propiedad](/es/language/specification#wire) antes de preparar el cliente.

Los paquetes `library` exportan funciones `public ffi fn` mediante una ABI versionada. `VelaAbiHeaderWriter` genera cabeceras C11 que acompañan a la biblioteca y al manifiesto.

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

## Versiones de la ABI {#abi-versions}

- **v1 y v2.** Admiten `Bool`, `Int`, `UInt`, `Long`, `Float`, `Double`, `Decimal`, `Text` y `Void`. Los resultados de texto y decimal se entregan con puntero de salida y estado.
- **v3.** `Array<T>` y `Option<T>` de un tipo escalar usan datos codificados con `VelaAbiCodec` y se exponen en C como `vela_buffer`. El manifiesto solo elige v3 cuando lo requiere la firma.

Se rechazan los búferes truncados o con datos sobrantes. Las exportaciones usan punteros de resultado para mantener la misma convención en C, Native AOT y los clientes administrados con `LibraryImport`.

## Fallos {#failures}

Un fallo nunca sale de una función exportada que devuelve `Text`, `Decimal`, `Void`, `Array<T>` u `Option<T>`. La función devuelve un estado: `0` si termina bien, `1` por un argumento incorrecto, `2` por texto que no es UTF-8, `6` cuando el programa canceló la operación, `7` por un tiempo agotado y `255` por cualquier otro fallo. El mensaje se queda en la biblioteca.

Un programa de Vela que llama a la biblioteca recibe `VelaIoException` con un estado distinto de `0`, o `VelaCancellationException` con `6`.

Una función que devuelve `Bool`, `Int`, `UInt`, `Long`, `Float` o `Double` no tiene estado. Un fallo en ella termina el proceso, así que captúralo antes de que la función devuelva el valor.

## Consumir Vela desde Vela {#consuming-vela-from-vela}
Un paquete puede llamar mediante su alias a funciones `public ffi fn` de otro paquete. Durante la compilación se comprueban las firmas escalares y la biblioteca se enlaza al publicar. El [ejemplo de biblioteca nativa](/es/examples/native-library) muestra la llamada desde C.
