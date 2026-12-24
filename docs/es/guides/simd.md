---
title: Calcular cuatro números a la vez
description: El tipo Double4, las funciones de vela.core.simd, cuándo son más rápidas y qué pasa con un número infinito.
---

# Calcular cuatro números a la vez

::: info Desde Vela 0.11.0
`vela.core.simd` usa las instrucciones vectoriales del procesador en imágenes, estadística y simulaciones. Para usar varios núcleos, consulta [`vela.core.parallel`](./parallel). Un programa puede [usar los dos](#speed).
:::

```vela
include vela.core.simd;

fn main() -> Void {
    let prices = simd.of(10.0, 20.0, 30.0, 40.0);
    let total = prices * 1.16 + 5.0;
    print(simd.sum(total));
}
```

Salida: `136`.

`Double4` es un valor con cuatro `Double`. `+`, `-`, `*` y `/` operan con los cuatro a la vez, y un `Double` o un `Int` junto a un `Double4` se usa cuatro veces.

Prueba primero las funciones para una lista entera. `simd.sum(values)`, `simd.dot(a, b)`, `simd.smallest(values)` y `simd.largest(values)` no necesitan `Double4` y son de 3 a 6 veces más rápidas que un bucle.

## Funciones {#functions}

`values` es un `Array<Double>` o una `List<Double>`. `a` y `b` son `Double4`, o uno de los dos es un número.

| Función | Qué hace |
| --- | --- |
| `of(a, b, c, d)`, `repeat(x)` | Crea un `Double4` con cuatro números, o con el mismo cuatro veces |
| `read(values, start)` | Lee cuatro elementos seguidos |
| `write(values, start, a)` | Cambia cuatro elementos seguidos |
| `get(a, position)` | Devuelve uno de los cuatro números. La primera posición es 0 |
| `sum(a)`, `sum(values)` | Suma los números |
| `dot(a, b)`, `dot(values, others)` | Multiplica los números de la misma posición y suma los resultados |
| `smallest(values)`, `largest(values)` | Devuelve un valor opcional, que está vacío cuando lo está la lista |
| `min(a, b)`, `max(a, b)` | Conserva el número menor o el mayor de cada posición |
| `abs(a)`, `sqrt(a)`, `floor(a)` | Aplica la función a cada número |
| `less(a, b)`, `less_or_equal(a, b)`, `equal(a, b)` | Compara cada posición y devuelve un `Mask4` |
| `select(mask, a, b)` | Toma el número de `a` donde la respuesta es verdadera, y el de `b` en las demás posiciones |
| `any(mask)`, `all(mask)`, `count(mask)` | Dice si alguna respuesta es verdadera, si lo son las cuatro, y cuántas |
| `sum_bytes(data)`, `dot_bytes(data, other)` | Suma o multiplica `Bytes` |

`Mask4` tiene cuatro respuestas. Únelas con `&` y `|`, y cámbialas con `!`. Un `if` necesita una sola respuesta, así que usa ahí `any` o `all`.

`a == b` dice si los cuatro números son iguales. `a < b` es un error, porque podría significar varias cosas.

## Un programa completo {#example}

Este programa describe una imagen, cambia su contraste y deja caer cuatro pelotas.

```powershell
vela run examples/simd-report.vela
```

<<< @/../examples/simd-report.vela{vela}

```text
before: from 0 to 255, mean 127.21, variance 5458.6
after:  from 0 to 255, mean 142.82, variance 8823.6
after 3 seconds the balls bounced 12 times and are at Double4(6, 34, 169, 549) centimeters
```

- **El final de una lista.** `adjust` trabaja en grupos de cuatro y termina los últimos elementos uno a uno. `read` y `write` fallan con `VelaIndexOutOfRangeException` si alguno de los cuatro elementos no existe.
- **Elegir en vez de saltar.** Los cuatro números siguen el mismo camino, así que `fall` calcula las dos posibilidades y `select` toma una para cada pelota.

## Números infinitos e indefinidos {#finite}

Un `Double` que se desborda lanza un fallo en la operación. En un `Double4`, el número queda infinito o indefinido, y el fallo llega cuando sale: en `get`, `sum`, `dot` o `write`.

```text
Invalid arithmetic operation 'sum of a number that is infinite or undefined'. (report.vela:12:11)
```

Así un número puede terminar antes que los otros tres, como en una imagen de Mandelbrot. Tres reglas evitan que el fallo se pierda:

- Toda operación con un número así da otro igual. Eso incluye `min`, `max` y una división entre infinito, que en otros lenguajes pueden ocultarlo.
- Solo `select` puede descartarlo. Una comparación con un número indefinido es falsa.
- `write` no cambia nada cuando falla, así que un array nunca contiene uno.

## El mismo resultado en todos los equipos {#order}

`Double4` siempre tiene cuatro números, también en un procesador con vectores más pequeños o más grandes. Un programa da el mismo resultado en todos.

`simd.sum` y `simd.dot` suman en grupos, así que las últimas cifras pueden ser distintas de las de un bucle normal.

## Cuándo es más rápido {#speed}

Tiempo en microsegundos del [programa de prueba](https://github.com/stescobedo92/VelaMiniCompiler/blob/master/benchmarks/simd/simd.vela), en un núcleo de un Intel i9-12900K con Windows 11. Las listas tienen 10 000 números. Cada cifra es la menor de 21 ejecuciones.

| Prueba | Bucle normal | `simd` | `simd` con `--cpu x86-64-v3` |
| --- | ---: | ---: | ---: |
| Mandelbrot de 1000 × 1000 | 46 214 | 14 988 | 11 864 |
| `sum` | 3,86 | 0,67 | 0,69 |
| `dot` | 5,78 | 1,13 | 1,31 |
| `largest` | 3,08 | 1,02 | 0,99 |
| Contraste y raíz cuadrada de cada píxel | 11,39 | 6,11 | 6,00 |

- **Añade los núcleos.** El mismo Mandelbrot tarda 2159 microsegundos cuando `parallel.sum` reparte sus filas entre 8 núcleos, 21 veces menos que el bucle normal. En un bucle paralelo, `write` acepta la fila de la iteración, como `rows[y]`. Rechaza un array que comparten todas las iteraciones.
- **El compilador ya se ocupa de los bucles sencillos.** Un bucle como `c[i] += x * b[i]` usa las instrucciones vectoriales sin este módulo. Mide antes de cambiar un bucle.
- **Usa [`--cpu`](./targets) cuando conozcas el equipo.** Sin esa opción, el programa funciona en cualquier procesador x64 y hace cada operación en dos mitades.
