---
title: "Biblioteca nativa y cliente en C"
description: "Exporta funciones mediante la ABI de Vela y consúmelas desde C11."
---

# Biblioteca nativa y cliente en C

El paquete `library` de `examples/packages/vela-math` exporta funciones `public ffi fn` mediante la ABI versionada de Vela.

## La biblioteca {#the-library}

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

La carpeta publicada contiene la biblioteca compartida (`vela_math.dll`, `libvela_math.so` o `.dylib` según el destino), la cabecera C11 y el manifiesto con cada exportación y su versión de ABI.

## El cliente en C {#the-c-caller}

Los escalares se llaman directamente. Los resultados `Text`, `Decimal`, `Array<T>` y `Option<T>` usan un puntero de salida y un código de estado. Pasa el puntero, comprueba el código, lee el resultado y libera los recursos con las funciones de la cabecera cuando corresponda.

```c
#include "vela_math.h"
#include <stdio.h>

int main(void) {
    printf("%lld\n", (long long)add(40, 2));
    return 0;
}
```

El resultado es `42`. `VelaAbiCodec` valida los límites de los búferes y devuelve un error para valores truncados o con bytes sobrantes. Consulta la [guía de interoperabilidad](/es/guides/native-interop) y `examples/packages/vela-cli-app` para ver cómo utilizar la biblioteca desde otro paquete.

Siguiente paso · [Depurar un programa en pausa](/es/examples/debug-session).
