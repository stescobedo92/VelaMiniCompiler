---
title: "Depurar un programa en pausa"
description: "Examina variables, evalúa expresiones de solo lectura y avanza paso a paso."
---

# Depurar un programa en pausa

Guarda el programa como `demo.vela`.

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

Configura un cliente DAP según la [guía de depuración](/es/guides/debugging). Coloca un punto de interrupción en `let total = 16;`. La ejecución se detiene **antes** de la instrucción.

## Inspeccionar variables {#inspect}

| Nombre | Tipo | Valor |
| --- | --- | --- |
| `scores` | `List<Int>` | `VelaVector<Int32> [7, 9]` con dos elementos indexados |
| `user` | `User` | `User { name = Ana, scores = … }` con dos campos |

Al expandir `user` aparecen `name` con el valor `"Ana"` y la lista `scores`. La variable `total` todavía no tiene valor porque su declaración sigue pendiente.

## Evaluar en modo de solo lectura {#evaluate-read-only}

| Expresión | Resultado |
| --- | --- |
| `scores[1]` | `9` de tipo `Int` |
| `user.scores[0]` | `7` de tipo `Int` |
| `user.name` | `"Ana"` de tipo `Text` |
| `user.name()` | Rechazada. Las llamadas están desactivadas. |
| `scores[0] + 1` | Rechazada. Los operadores están desactivados. |

Al continuar, el programa imprime `Ana` y devuelve el código 16. La ejecución paso a paso actualiza los valores en cada instrucción, incluida una expresión vigilada como `user.scores[1]`.

::: tip Rendimiento
El depurador crea la instantánea bajo demanda durante la pausa. Admite 50 elementos por valor, tres niveles de profundidad y texto truncado. Al ejecutar sin pausas solo comprueba la ubicación de cada instrucción.
:::
