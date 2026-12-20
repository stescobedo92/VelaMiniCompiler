---
title: "Primeros pasos y flujo de control"
description: "Usa bucles, selección y recursión con comprobaciones de desbordamiento."
---

# Primeros pasos y flujo de control

Los ejemplos están basados en `examples/hello.vela`, `examples/control-flow.vela` y `examples/factorial.vela`.

## Saludo {#hello}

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

El programa imprime `Hello, Vela!`.

## Bucles, `break`, `continue` y `switch` {#loops-break-continue-and-switch}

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

El resultado es `loop completed with expected total` seguido de `25`.

## Recursión con una precondición {#recursion-with-a-checked-precondition}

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

El resultado es `3628800`. Si el factorial excede el rango de `Int`, la ejecución se detiene con un error que indica la ubicación en el código.

Siguiente paso · [Registros, enumeraciones y match](/es/examples/records-enums-match).
