---
title: "Registros, enumeraciones y match"
description: "Desestructura valores y trata los casos de Option y Result."
---

# Registros, enumeraciones y match

Ejemplos basados en `examples/destructuring.vela` y `examples/match-option-result.vela`.

## Registros y desestructuración {#records-and-destructuring}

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

El resultado es `api`, `8`, `localhost` y `8080`.

## Copias con otros valores {#copies}

El programa `examples/record-updates.vela` aplica eventos a un registro. `with` devuelve una copia y el primer registro no cambia.

<<< @/../examples/record-updates.vela

Salida: `Ada 1 London`, `Ada 6 Paris`, `pack`, `2 pay send`. Este programa necesita una CLI posterior a la versión 0.7.0.

## Enumeraciones con datos {#enums-with-data}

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

`match` exige cubrir todas las variantes. Si quitas la rama `Empty`, la compilación falla.

## `Option` y `Result` {#option-and-result}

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

El resultado es `21`, `missing`, `42` y `error: not available`. Para depurar también puedes imprimir `Some(21)`, `None`, `Ok(42)` y `Err(not available)`.

Siguiente paso · [Informe JSON](/es/examples/json-file-report).
