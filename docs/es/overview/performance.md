---
title: Rendimiento
description: Vela comparado con C++, Rust, Go y C# en treinta y tres programas y un servidor HTTP, con el código y el comando para repetirlo.
---

# Rendimiento

De media en las diecinueve pruebas que usamos para mejorar el compilador, Vela 0.14.0 es más rápido que C++, Rust, Go y C#. En [otros catorce programas](#general), tarda un 34 % más que C++, un 34 % más que Rust y un 13 % más que Go, y más o menos lo mismo que C#. Comprueba cada número entero, índice y resultado real mientras se ejecuta, y usa más memoria que C++, Rust y Go. Esta página muestra todos los resultados, también aquellos en los que Vela pierde.

Para medir tu aplicación, consulta [Medir y mejorar el rendimiento](../guides/performance-tuning). La guía explica cómo leer un perfil, reservar espacio para listas y mapas y comparar la latencia y la memoria antes y después de un cambio.

Estas pruebas usan un núcleo y bucles normales. Vela también puede [repartir un bucle entre varios núcleos](../guides/parallel#speed) y [calcular cuatro números a la vez](../guides/simd#speed). Los demás lenguajes también pueden hacerlo, así que esos tiempos no están en esta comparación.

| Tiempo de Vela comparado con | Las 19 pruebas | Sin `map` ni `trees` |
| --- | ---: | ---: |
| C++ | 36 % menos | 30 % menos |
| Rust | 27 % menos | 23 % menos |
| Go | 35 % menos | 38 % menos |
| C# | 37 % menos | 40 % menos |

Cada número es la media geométrica, así que todas las pruebas cuentan igual. `map` y `trees` miden el mapa de la biblioteca estándar y el reparto de memoria más que el compilador, y C++ y Rust pueden usar otros más rápidos. Por eso la segunda columna las deja fuera.

## Diecinueve programas {#programs}

Milisegundos, así que menos es mejor. El más rápido está en negrita.

| Prueba | Vela | C++ | Rust | Go | C# |
| --- | ---: | ---: | ---: | ---: | ---: |
| `fib` | **188,5** | 207,3 | 206,6 | 310,4 | 226,0 |
| `sieve` | 56,2 | 57,1 | 55,5 | **52,9** | 59,2 |
| `matrix` | **16,9** | 18,8 | 19,1 | 39,7 | 64,5 |
| `nbody` | 63,6 | 73,5 | **60,7** | 105,2 | 68,1 |
| `map` | **118,2** | 476,9 | 154,0 | 158,8 | 118,8 |
| `trees` | 57,0 | 197,7 | 199,3 | **56,0** | 56,9 |
| `fannkuch` | **129,0** | 130,4 | 133,7 | 137,8 | 132,9 |
| `spectral` | **27,4** | 31,5 | 31,6 | 31,1 | 31,4 |
| `mandelbrot` | **31,0** | 40,4 | 40,2 | 40,7 | 44,1 |
| `queens` | 34,9 | 35,9 | 32,6 | **31,0** | 33,9 |
| `quicksort` | 64,5 | 58,5 | 62,6 | **57,6** | 61,5 |
| `levenshtein` | **15,3** | 29,1 | 26,9 | 49,2 | 48,5 |
| `crc` | **18,4** | 60,0 | 63,7 | 56,3 | 64,3 |
| `shapes` | 17,9 | 21,1 | 23,4 | 51,7 | **16,4** |
| `graph` | **24,8** | 48,9 | 39,7 | 30,4 | 56,1 |
| `words` | **33,6** | 34,4 | 54,6 | 42,7 | 39,2 |
| `closures` | **8,6** | 15,0 | 15,6 | 19,5 | 30,3 |
| `sort` | 14,8 | 36,8 | **13,9** | 46,0 | 61,7 |
| `text` | **15,7** | 46,3 | 21,0 | 20,1 | 30,3 |

Cada programa tiene el mismo algoritmo en los cinco lenguajes, sin `unsafe`, sin instrucciones vectoriales escritas a mano y sin otro gestor de memoria. La tabla muestra el menor tiempo de 70 ejecuciones, y la prueba falla si dos lenguajes dan resultados distintos.

Una diferencia menor del 10 % dice poco. El lugar que ocupa una función dentro del programa cambia el resultado aunque su código sea el mismo: `fib` tarda entre 180 y 220 ms en Vela, y `shapes` tardaba 20 o 51 ms en C++. Por eso C++ alinea sus funciones con `-falign-functions=64`, que le da su buen resultado.

### Dónde Vela va por detrás {#behind}

En doce pruebas, Vela es el más rápido. En las otras siete, otro lenguaje tarda menos:

| Prueba | Vela | El más rápido | Cuánto más tarda Vela |
| --- | ---: | ---: | ---: |
| `queens` | 34,9 | 31,0 (Go) | 13 % |
| `quicksort` | 64,5 | 57,6 (Go) | 12 % |
| `shapes` | 17,9 | 16,4 (C#) | 9 % |
| `sieve` | 56,2 | 52,9 (Go) | 6 % |
| `sort` | 14,8 | 13,9 (Rust) | 6 % |
| `nbody` | 63,6 | 60,7 (Rust) | 5 % |
| `trees` | 57,0 | 56,0 (Go) | 2 % |

Menos en `queens` y `quicksort`, la diferencia es menor que el 10 % que puede cambiar el lugar de una función.

### Memoria {#memory}

Megabytes, el máximo que tuvo cada programa. Un programa de Vela empieza en unos 8 MB porque incluye un recolector de basura.

| Prueba | Vela | C++ | Rust | Go | C# |
| --- | ---: | ---: | ---: | ---: | ---: |
| `fib` | 8 | **4** | 5 | 6 | 8 |
| `sieve` | 49 | **24** | 24 | 48 | 51 |
| `matrix` | 33 | **10** | 10 | 18 | 33 |
| `nbody` | 8 | **4** | 5 | 6 | 8 |
| `map` | 307 | 102 | **62** | 84 | 346 |
| `trees` | 37 | **12** | 13 | 19 | 37 |
| `fannkuch` | 8 | **4** | 5 | 6 | 8 |
| `spectral` | 9 | **4** | 5 | 6 | 8 |
| `mandelbrot` | 8 | **4** | 5 | 6 | 8 |
| `queens` | 8 | **4** | 5 | 6 | 8 |
| `quicksort` | 13 | **8** | 8 | 20 | 12 |
| `levenshtein` | 9 | **4** | 5 | 7 | 9 |
| `crc` | 13 | **8** | 8 | 20 | 12 |
| `shapes` | 9 | **4** | 5 | 7 | 9 |
| `graph` | 76 | **18** | 21 | 43 | 74 |
| `words` | 30 | **4** | 5 | 13 | 30 |
| `closures` | 9 | **4** | 5 | 7 | 10 |
| `sort` | 58 | **12** | 13 | 25 | 38 |
| `text` | 52 | 25 | **14** | 36 | 92 |

El recolector decide cuándo trabaja, así que `map`, `sieve` y `matrix` pueden usar un tercio más o menos en otra ejecución. También espera antes de devolver la memoria. Si un servidor tiene poca, pon un límite con [`DOTNET_GCHeapHardLimit`](https://learn.microsoft.com/es-es/dotnet/core/runtime-config/garbage-collector#heap-limit), cuyo valor es hexadecimal: `10000000` son 256 MB. El programa recoge la memoria más a menudo y falla si necesita más.

### El código {#code}

| Prueba | Qué hace | Código |
| --- | --- | --- |
| `fib` | Llama a una función recursiva 331 millones de veces | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L13) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L24) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L12) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L21) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L8) |
| `sieve` | Busca los primos hasta 20 millones | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L17) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L28) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L15) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L22) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L10) |
| `matrix` | Multiplica dos matrices de 512 × 512 | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L34) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L43) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L31) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L37) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L25) |
| `nbody` | Mueve cinco cuerpos que se atraen | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L68) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L69) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L60) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L63) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L54) |
| `map` | Escribe y lee números en un mapa | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L101) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L99) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L102) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L95) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L86) |
| `trees` | Crea y recorre muchos objetos pequeños | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L136) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L132) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L137) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L127) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L113) |
| `fannkuch` | Invierte las permutaciones de 10 números | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L144) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L140) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L144) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L135) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L121) |
| `spectral` | Calcula una norma con muchas divisiones | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L231) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L219) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L220) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L215) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L199) |
| `mandelbrot` | Repite un bucle corto de números reales | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L254) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L236) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L238) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L237) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L220) |
| `queens` | Coloca 12 reinas en un tablero | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L297) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L272) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L278) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L279) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L259) |
| `quicksort` | Ordena un arreglo con código del programa | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L329) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L303) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L313) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L310) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L285) |
| `levenshtein` | Compara dos secuencias de 5000 números | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L345) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L319) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L328) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L326) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L302) |
| `crc` | Calcula CRC-32 byte a byte | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L383) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L352) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L360) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L362) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L335) |
| `shapes` | Llama a métodos de una interfaz | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L439) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L409) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L410) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L396) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L354) |
| `graph` | Recorre un grafo hecho de listas | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L462) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L432) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L433) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L420) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L374) |
| `words` | Cuenta textos en un mapa | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L500) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L462) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L463) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L452) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L409) |
| `closures` | Llama a una función que recibe | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L526) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L541) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L486) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L477) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L472) |
| `sort` | Ordena 500 000 registros por dos campos | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L544) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L484) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L512) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L506) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L429) |
| `text` | Crea y lee un texto de 200 000 líneas | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L564) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L510) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L522) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L526) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L445) |

## Otros catorce programas {#general}

El optimizador se escribió con las diecinueve pruebas anteriores a la vista, así que son un caso favorable para Vela. Estos catorce se escribieron después, para saber qué pasa con otros programas. También buscamos causas en ellos, pero cada mejora se escribe con otro ejemplo, y estos solo dicen si funciona.

| Tiempo de Vela comparado con | Los 14 programas |
| --- | ---: |
| C++ | 34 % más |
| Rust | 34 % más |
| Go | 13 % más |
| C# | 2 % más |

Milisegundos, el menor de 75 ejecuciones:

| Prueba | Vela | C++ | Rust | Go | C# |
| --- | ---: | ---: | ---: | ---: | ---: |
| `json` | 12,6 | **7,7** | 8,1 | 9,2 | 10,6 |
| `dijkstra` | 16,8 | 12,4 | **7,3** | 12,5 | 16,3 |
| `life` | 52,6 | **29,3** | 47,7 | 43,1 | 42,3 |
| `lz` | 16,5 | 15,4 | 13,7 | **13,5** | 14,2 |
| `vm` | 32,3 | **21,0** | 27,6 | 27,5 | 25,6 |
| `bigint` | 10,9 | 6,6 | 6,3 | **5,1** | 6,5 |
| `hash32` | 19,7 | 8,9 | **8,8** | 10,0 | 11,4 |
| `kruskal` | **14,0** | 31,8 | 15,1 | 43,7 | 39,6 |
| `bst` | 27,9 | 33,1 | 35,3 | **26,1** | 27,1 |
| `knapsack` | 10,4 | **4,3** | 7,6 | 12,1 | 7,5 |
| `lu` | 7,0 | **5,7** | **5,7** | 11,0 | 15,9 |
| `logs` | 16,3 | 22,6 | 19,2 | **13,0** | 24,8 |
| `collatz` | 69,9 | **29,1** | 29,6 | 48,4 | 47,6 |
| `rpn` | 24,7 | 19,9 | 22,8 | **19,5** | 27,6 |

| Prueba | Qué hace |
| --- | --- |
| `json` | Crea un texto JSON de 80 000 objetos y lo lee con su propio analizador |
| `dijkstra` | Busca los caminos más baratos de una cuadrícula con su propio montículo |
| `life` | Calcula 200 pasos del juego de la vida |
| `lz` | Comprime un millón de números y los recupera |
| `vm` | Interpreta un programa pequeño, instrucción a instrucción |
| `bigint` | Calcula el factorial de 5000 con una lista de `Long` |
| `hash32` | Mezcla bloques con las operaciones de SHA-256 |
| `kruskal` | Busca el árbol más barato de un grafo con 400 000 aristas |
| `bst` | Añade 200 000 claves a un árbol binario de búsqueda |
| `knapsack` | Llena una mochila con los objetos de más valor |
| `lu` | Factoriza una matriz de 450 × 450 |
| `logs` | Lee 100 000 líneas y las suma por usuario |
| `collatz` | Sigue la sucesión de Collatz de 300 000 números |
| `rpn` | Evalúa una expresión hecha de casos de un enum |

Hay tres motivos principales:

- **Las comprobaciones de números enteros.** En `bigint` son la mayor parte de la diferencia, y en `collatz` y `life` una parte.
- **Las sumas que pierden los bits altos.** `hash32` las usa, con 32 bits, en los demás lenguajes. Vela no las tiene, así que su programa usa `Long`, desplazamientos y una máscara.
- **Los bucles que otros compiladores reconocen.** En `knapsack`, C++ calcula varios números a la vez. En `dijkstra`, Rust evita un salto que el procesador no puede predecir.

La tabla tiene los tiempos del compilador de la 0.14.0. Los programas se añadieron después, así que están en la rama `master`:

```console
git clone https://github.com/stescobedo92/VelaMiniCompiler.git
cd VelaMiniCompiler
node benchmarks/languages/run.mjs --suite general --rounds 15 --warmup 1 --memory yes
```

La orden usa el `vela` que tengas instalado. Con `--vela` puedes escribir otro. Si el procesador tiene núcleos rápidos y lentos, añade `--cores` con una máscara de los rápidos, como `5555` en el nuestro. El equipo es el de las [otras pruebas](#repeat). Los compiladores fueron clang 22.1.3, rustc 1.101.0, Go 1.27.5 y el SDK de .NET 10.0.405. Los [resultados completos](https://github.com/stescobedo92/VelaMiniCompiler/blob/master/benchmarks/languages/results/phase1/README.md) comparan las medianas en lugar de los tiempos menores, así que sus medias son algo distintas. También tienen otra vez las diecinueve pruebas: `map` tarda allí 71 ms y usa 137 MB, porque la tabla de arriba es de antes de los últimos cambios de la 0.14.0 en los mapas. La mayoría de los demás tiempos son parecidos.

## Un servidor HTTP {#http}

Peticiones por segundo y, debajo, el tiempo en el que el 99 % de las peticiones tuvo respuesta. El servidor tenía 2 núcleos del procesador (4 hilos) y 64 conexiones preguntaban a la vez.

| Petición | Vela | Go | Rust | C# |
| --- | ---: | ---: | ---: | ---: |
| Texto corto | 171 285<br>1,50 ms | 161 162<br>1,80 ms | 133 744<br>3,65 ms | **177 713**<br>1,50 ms |
| Lista en JSON | **152 874**<br>1,50 ms | 105 124<br>3,09 ms | 111 076<br>4,22 ms | 143 263<br>1,06 ms |
| Parte de la dirección | **184 568**<br>1,50 ms | 160 081<br>1,96 ms | 132 046<br>3,65 ms | 183 282<br>1,05 ms |
| JSON de entrada y salida | **168 447**<br>1,00 ms | 122 202<br>2,60 ms | 115 472<br>4,21 ms | 154 506<br>1,05 ms |

Go usa `net/http`, Rust usa axum y C# usa ASP.NET Core. Vela funciona sobre el mismo servidor que C#, así que una diferencia entre esos dos está en el código que lo rodea. La prueba solo se hizo en Windows, y Go y Rust suelen compararse en Linux. Mide en tu propio sistema antes de decidir.

## Después de la 0.14 {#after-0-14}

Estos cambios están en el repositorio y saldrán en la próxima versión. Son para los bucles cuyo camino depende de los datos.

Un procesador empieza el código que sigue a una condición antes de saber el resultado. Cuando se equivoca, tira ese trabajo, y eso cuesta tanto como varias vueltas de un bucle corto. En `quicksort` y `queens` se equivocaba muy a menudo, y en eso se iba la mayor parte del tiempo.

- **Varios elementos en una comparación.** `while a[i] < pivot { i += 1; }` solo mueve un índice. El programa compara cuatro elementos o más a la vez y va directamente al que termina el bucle.
- **Un salto para varios elementos.** `!used[c] && !left[row + c] && !right[row - c + n]` tenía un salto por elemento. Cuando el programa ha visto que todos existen, los lee y salta una sola vez.
- **Un índice que ya se leyó.** Después de `a[i]`, el programa sabe que `i` no es negativo y que `i + 1` cabe en un `Int`, así que `i += 1` no lleva comprobación.

Los dos primeros hacen más trabajo para tener menos saltos, así que solo son más rápidos cuando el procesador se equivoca. Eso depende de los datos, así que el compilador escribe dos versiones del bucle, la nueva y la misma de antes, y el programa elige mientras se ejecuta:

- Con varios elementos en una comparación, mira 128 vueltas de la versión nueva. Si el procesador las habría acertado, el bucle vuelve a la de antes, y lo intenta otra vez más tarde.
- Con un salto para varios elementos, el bucle empieza con la versión de antes. Después de 131.072 vueltas, el programa cronometra unos miles de vueltas de cada versión y sigue con la más rápida. Más tarde vuelve a medir, porque los datos pueden cambiar. Un bucle de 65.536 vueltas o más no espera: el programa mira 128 vueltas.

Cada hilo elige por su cuenta. La elección cambia el tiempo y nunca el resultado.

Todas las comprobaciones que pueden fallar siguen ahí. Si un elemento no existe, lo avisa el código normal, con el mismo mensaje, la misma línea y el mismo valor del índice que antes.

| Cambio | Qué necesita |
| --- | --- |
| Varios elementos en una comparación | Un `while` que solo suma o resta 1, dentro de otro bucle que tenga por delante 256 elementos o más. Su condición compara el elemento de un `Array` o una `List` con un valor que no cambia, y también puede tener el límite del índice. Los elementos son `Bool` o números enteros que no sean `Decimal`. Necesita un procesador x64 |
| Un salto para varios elementos | Tres o cuatro elementos de `Array` unidos con `&&` o `||` dentro de un bucle. Sus índices no cambian, o avanzan un elemento en cada vuelta |
| Un índice que ya se leyó | Una variable `Int` |

El bucle con dos versiones no puede tener `break`, `return`, un número real ni otro bucle que haga algo más que mover un índice, y la condición de un `while` no puede llamar a funciones. La función no puede ser genérica ni `async`, ni tener lambdas. Sin esas condiciones, el bucle queda como antes.

Estos casos tardan más que antes:

- Un bucle de 5 a 10 vueltas que empieza muy a menudo tarda cerca de un 5 % más, porque cada vez mira qué versión toca.
- Una función que tiene uno de estos bucles, pero que casi siempre termina antes de llegar a él, tarda hasta un nanosegundo más en cada llamada.

Una función que se llama a sí misma dentro de uno de estos bucles también gasta más memoria de la pila en cada llamada: en una prueba, la pila alcanzó para 50.000 llamadas y no para 80.000.

## De la 0.13 a la 0.14 {#from-0-13}

Cambian tres programas. Las demás pruebas varían un 5 % o menos, que es lo que puede cambiar el lugar de una función. El código de los programas es el mismo.

| Prueba | 0.13.0 | 0.14.0 | Tiempo |
| --- | ---: | ---: | ---: |
| `crc` | 63,6 | 17,8 | -72 % |
| `closures` | 17,3 | 8,6 | -50 % |
| `graph` | 33,5 | 23,9 | -29 % |

- **Ocho pasos de una tabla a la vez.** En `crc`, cada paso lee una tabla en un lugar que depende del paso anterior, así que el procesador tiene que esperar. Ahora el programa mira la tabla antes de empezar. Si permite juntar pasos, como las tablas de CRC, da ocho a la vez. Con cualquier otra tabla da los pasos uno a uno.
- **Dos resultados de una función a la vez.** `closures` suma lo que devuelve una función que recibe. El programa calcula los resultados de dos en dos cuando ninguna operación de la función puede fallar con esos números.
- **Listas dentro de otra lista.** `graph` tiene una lista con los vecinos de cada nodo, y todas están dentro de otra lista. Antes, cada una era un objeto aparte. Ahora la lista de fuera tiene el tamaño y los elementos de cada una, así que el programa espera a la memoria una vez menos en cada nodo.
- **Colecciones que se usan otra vez.** Si cada vuelta de un bucle crea un arreglo o una lista de números, el programa vacía los de la vuelta anterior en lugar de crear otros.

Todas las comprobaciones siguen ahí. Si un número o un índice puede fallar, el programa da esos pasos uno a uno, y el fallo tiene el mismo mensaje y la misma línea que antes.

En `crc`, los demás lenguajes dan los pasos uno a uno, porque ese es el código de la prueba. En cualquiera de ellos puedes escribir a mano una versión que dé ocho a la vez.

Cada cambio necesita que el programa cumpla unas condiciones. Si no las cumple, funciona como antes.

| Cambio | Qué necesita |
| --- | --- |
| Pasos de una tabla | `x = (x >> 8) ^ table[(x ^ item) & 255]` en un bucle de al menos 16 elementos. Los pasos se juntan a partir de 8192 |
| Resultados de dos en dos | Una suma de `Int` o `Long` con al menos 64 elementos que no sean negativos, y una función con `+`, `-`, `*`, operaciones con bits, y `/` o `%` entre un número fijo |
| Listas dentro de otra lista | Una variable que no sale de su función y que solo usa las listas con `append`, `pop`, `clear`, `copy`, `count` y `for`. Leer `lists[i][j]` o pasar una de las listas a otra función las hace objetos |
| Colecciones que se usan otra vez | Arreglos y listas de números o `Bool` que no salen de su vuelta. Ocupan memoria hasta que la función termina |

Las matrices muy pequeñas también mejoran. Un producto de matrices de 4 × 4 tardaba en la 0.13 alrededor de un 10 % más que en la 0.12, y ahora tarda un 9 % menos. Entre 8 × 8 y 12 × 12 tarda hasta un 5 % más que en la 0.13, pero menos que en la 0.12.

## De la 0.12 a la 0.13 {#from-0-12}

Cambian cuatro programas. Las demás pruebas varían un 10 % o menos, que es lo que pueden cambiar el lugar de una función o el recolector de basura. El código de los programas es el mismo.

| Prueba | 0.12.0 | 0.13.0 | Tiempo |
| --- | ---: | ---: | ---: |
| `levenshtein` | 34,6 | 15,2 | -56 % |
| `matrix` | 25,8 | 16,1 | -38 % |
| `mandelbrot` | 47,2 | 30,3 | -36 % |
| `spectral` | 39,0 | 27,3 | -30 % |

- **Cuatro filas en una pasada.** `matrix` suma una fila de números al mismo resultado en cada vuelta. Ahora cuatro vueltas van juntas, así que el programa lee y escribe el resultado una vez en lugar de cuatro.
- **Dos divisiones a la vez.** `spectral` suma muchas divisiones. El programa las calcula de dos en dos y las suma en el orden de tu código, así que la suma tiene los mismos dígitos.
- **Filas que usan el elemento anterior.** `levenshtein` toma el menor de tres números, y uno de ellos es el resultado de la vuelta anterior. El programa calcula cuatro resultados a la vez.
- **Dos píxeles a la vez.** `mandelbrot` repite un `while` corto para cada píxel. Dos vueltas del bucle de fuera avanzan juntas hasta que una termina, y después cada una acaba por su cuenta.

Todas las comprobaciones siguen ahí. Si uno de esos resultados es infinito, indefinido o demasiado grande, el programa repite esa parte vuelta a vuelta. El fallo tiene el mismo mensaje y la misma línea que antes, y los arreglos tienen los mismos valores.

Estos cambios necesitan bucles sencillos: números, operaciones y funciones que solo devuelven una expresión. Los dos primeros funcionan con `Array` y `List`, y el tercero, con `Array`. `matrix` necesita filas de al menos ocho `Double`. En un procesador sin instrucciones vectoriales, o con menos vueltas, el bucle funciona como antes. Un producto de matrices de 4 × 4 tarda hasta un 9 % más, algo que corrige la [0.14](#from-0-13), y uno de 8 × 8, un 14 % menos.

## De la 0.11 a la 0.12 {#from-0-11}

Cambian tres programas. Las demás pruebas varían un 8 % o menos, que es lo que puede cambiar el lugar de una función. El código de los programas es el mismo.

| Prueba | 0.11.0 | 0.12.0 | Tiempo |
| --- | ---: | ---: | ---: |
| `graph` | 59,8 | 36,4 | -39 % |
| `nbody` | 95,0 | 64,3 | -32 % |
| `closures` | 22,2 | 17,6 | -21 % |

- **Una comprobación para muchas vueltas.** `nbody` cambia los campos `Double` de los objetos de una lista. Un bucle como ese da 64 vueltas y después comprueba juntos todos sus resultados. Si un resultado es infinito o indefinido, o un índice es incorrecto, el programa devuelve a los objetos sus valores y repite esas vueltas una a una. El fallo tiene el mismo mensaje, la misma línea y los mismos valores en los objetos que antes. Cuando dos campos contiguos tienen la misma operación, el programa calcula los dos a la vez.
- **Listas que llegan antes de usarse.** `graph` saca de una lista el número de la siguiente lista que leerá. El programa pide a la memoria las listas de las próximas vueltas mientras trabaja en la actual.
- **Sumas que siempre caben.** `closures` suma un número pequeño en cada vuelta. Cuando el mayor resultado posible cabe en el tipo de la variable, la suma no lleva comprobación.

El primer cambio necesita un `for` sobre un rango con otro bucle dentro, al menos 32 vueltas y objetos cuya clase no sea genérica. Un bucle que llama a una función que no es de `vela.core.math`, o que contiene un `if`, comprueba cada resultado como antes.

## De la 0.10 a la 0.11 {#from-0-10}

Cambian tres programas. Las demás pruebas varían un 5 % o menos, que es lo que puede cambiar el lugar de una función. El código de los programas es el mismo.

| Prueba | 0.10.0 | 0.11.0 | Tiempo |
| --- | ---: | ---: | ---: |
| `text` | 36,8 | 17,4 | -53 % |
| `sort` | 27,5 | 14,8 | -46 % |
| `words` | 41,0 | 33,9 | -17 % |

`sort` necesita 58 MB en vez de 86, y `text`, 53 MB en vez de 86.

- **Registros dentro de la lista.** Una lista de registros pequeños contiene sus campos, un registro detrás de otro. Antes contenía referencias, y el programa tenía que buscar cada objeto en la memoria. Un registro es pequeño cuando tiene hasta cuatro campos, 32 bytes y dos referencias, y no se contiene a sí mismo. Se escribe igual que antes.
- **Partes de un texto.** `text.split`, `text.lines`, `text.slice` y `text.trim` devuelven una parte del texto original sin copiarla, cuando tu programa solo la lee. Si guardas la parte en una lista, un mapa o un campo, el programa crea un texto propio, así que una parte pequeña nunca retiene un texto grande en la memoria.
- **Sumas en un mapa.** `counts[word] = counts.get_or(word, 0) + 1` y `counts[word] += 1` buscan la clave una sola vez.

Estos programas no usan tipos vectoriales. Para escribir uno que sí los use, consulta [Calcular cuatro números a la vez](../guides/simd#speed).

## De la 0.9.0 a la 0.9.1 {#patch}

Cambian dos programas, y las demás pruebas tardan lo mismo.

| Prueba | 0.9.0 | 0.9.1 | Tiempo |
| --- | ---: | ---: | ---: |
| `levenshtein` | 59,6 | 35,3 | -41 % |
| `sort` | 57,2 | 35,5 | -38 % |

### Ordenar registros {#sort}

Esta función compara dos números de cada registro:

```vela
sales.sort_with(fn(a: Sale, b: Sale) -> Int {
    if a.total != b.total { return b.total - a.total; }
    return a.id - b.id;
});
```

El compilador prueba todos los órdenes que pueden tener los números, y descubre que ordena por `total` de mayor a menor y después por `id`. El programa lee esos números una sola vez y los ordena como números enteros. Funciona con hasta tres números, fechas o instantes, escribas como escribas la función. Una lista de menos de 192 elementos, una resta que podría desbordarse o un `NaN` siguen usando la función.

### Bucles que leen el elemento anterior {#loops}

Un bucle sobre un `Array<Int>` o un `Array<Long>` que lee `row[j]` y `row[j - 1]` guarda el elemento para la vuelta siguiente en vez de leerlo otra vez. Antes, el programa comprueba que los arreglos del bucle son distintos. Dentro de un bucle, `math.min`, `math.max` y `if x < best { best = x; }` no tienen saltos cuando cada vuelta tiene su propio `best`.

## De la 0.8.1 a la 0.9.0 {#before}

Los diecisiete programas que la 0.8.1 también compila tardan un 58 % menos de media.

| Prueba | 0.8.1 | 0.9.0 | Tiempo |
| --- | ---: | ---: | ---: |
| `fib` | 396,5 | 185,7 | -53 % |
| `sieve` | 79,4 | 57,0 | -28 % |
| `matrix` | 476,2 | 25,7 | -95 % |
| `nbody` | 213,4 | 93,5 | -56 % |
| `map` | 159,2 | 122,9 | -23 % |
| `trees` | 184,3 | 56,7 | -69 % |
| `fannkuch` | 434,8 | 127,8 | -71 % |
| `spectral` | 164,2 | 38,9 | -76 % |
| `mandelbrot` | 62,3 | 45,8 | -26 % |
| `queens` | 51,5 | 34,5 | -33 % |
| `quicksort` | 105,4 | 63,6 | -40 % |
| `levenshtein` | 219,9 | 57,3 | -74 % |
| `crc` | 118,8 | 63,0 | -47 % |
| `shapes` | 36,9 | 17,4 | -53 % |
| `graph` | 83,5 | 60,7 | -27 % |
| `words` | 50,3 | 44,7 | -11 % |
| `closures` | 88,3 | 21,7 | -75 % |

Un servidor responde más peticiones:

| Petición | 0.8.1 | 0.9.0 | Peticiones por segundo |
| --- | ---: | ---: | ---: |
| Texto corto | 121 183 | 163 757 | +35 % |
| Lista en JSON | 132 342 | 143 844 | +9 % |
| Parte de la dirección | 167 358 | 181 780 | +9 % |
| JSON de entrada y salida | 147 972 | 166 797 | +13 % |

Un programa nativo pasó de 0,99 a 1,23 MiB. Usa `vela build --optimize size` si te importa más el tamaño.

No tienes que cambiar tu código. Compila otra vez el programa con la 0.9 y los paquetes que usa reciben las mismas mejoras.

## Repetir la prueba {#repeat}

Instala los compiladores que quieras comparar. Un lenguaje sin su compilador se deja fuera.

```console
git clone --branch v0.14.0 https://github.com/stescobedo92/VelaMiniCompiler.git
cd VelaMiniCompiler
node benchmarks/languages/run.mjs --rounds 7 --memory yes
```

Estos resultados son de un Intel Core i9-12900K con Windows 11, en sus núcleos rápidos y con el equipo casi en reposo. Los compiladores fueron clang 22.1.3, rustc 1.99.1, Go 1.27.5 y el SDK de .NET 10.0.405, todos optimizando para velocidad. Las [instrucciones](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/README.md) explican las opciones y la prueba HTTP.
