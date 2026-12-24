---
title: Rendimiento
description: Vela comparado con C++, Rust, Go y C# en diecinueve programas y un servidor HTTP, con el código y el comando para repetirlo.
---

# Rendimiento

En estas pruebas Vela 0.11.0 es más rápido que Go y C#, y está cerca de C++ y Rust. Comprueba cada número entero, índice y resultado real mientras se ejecuta, y usa más memoria que C++, Rust y Go. Esta página muestra todos los resultados, también aquellos en los que Vela pierde.

Estas pruebas usan un núcleo y bucles normales. Vela también puede [repartir un bucle entre varios núcleos](../guides/parallel#speed) y [calcular cuatro números a la vez](../guides/simd#speed). Los demás lenguajes también pueden hacerlo, así que esos tiempos no están en esta comparación.

| Tiempo de Vela comparado con | Las 19 pruebas | Sin `map` ni `trees` |
| --- | ---: | ---: |
| C++ | 15 % menos | 3 % menos |
| Rust | 1 % menos | 8 % más |
| Go | 13 % menos | 14 % menos |
| C# | 15 % menos | 17 % menos |

Cada número es la media geométrica, así que todas las pruebas cuentan igual. `map` y `trees` miden el mapa de la biblioteca estándar y el reparto de memoria más que el compilador, y C++ y Rust pueden usar otros más rápidos. Por eso la segunda columna las deja fuera.

## Diecinueve programas {#programs}

Milisegundos, así que menos es mejor. El más rápido está en negrita.

| Prueba | Vela | C++ | Rust | Go | C# |
| --- | ---: | ---: | ---: | ---: | ---: |
| `fib` | **193,1** | 221,3 | 216,2 | 314,9 | 235,9 |
| `sieve` | 59,2 | 60,9 | 59,2 | **56,5** | 62,5 |
| `matrix` | 26,4 | **19,6** | 20,4 | 41,7 | 66,9 |
| `nbody` | 96,9 | 75,1 | **62,8** | 106,3 | 69,8 |
| `map` | 137,1 | 524,3 | 174,0 | 183,2 | **130,5** |
| `trees` | 60,7 | 217,0 | 216,9 | **56,3** | 60,8 |
| `fannkuch` | **132,7** | 132,9 | 137,5 | 142,2 | 136,7 |
| `spectral` | 40,3 | 32,1 | 32,2 | 31,7 | **31,6** |
| `mandelbrot` | 47,5 | 41,7 | **41,4** | 41,9 | 44,9 |
| `queens` | 35,9 | 37,2 | 33,2 | **32,4** | 34,5 |
| `quicksort` | 66,3 | 59,5 | 63,2 | **58,9** | 62,6 |
| `levenshtein` | 35,2 | 29,8 | **27,7** | 50,3 | 49,2 |
| `crc` | 65,7 | 61,7 | 65,6 | **58,1** | 65,2 |
| `shapes` | 18,3 | 21,7 | 23,5 | 52,3 | **16,7** |
| `graph` | 66,1 | 51,5 | 40,9 | **33,6** | 62,5 |
| `words` | 36,0 | **35,0** | 55,3 | 43,6 | 41,6 |
| `closures` | 22,6 | 15,9 | **15,6** | 19,5 | 31,0 |
| `sort` | 15,0 | 37,2 | **14,3** | 46,9 | 64,5 |
| `text` | **16,6** | 48,5 | 21,5 | 21,2 | 31,5 |

Cada programa tiene el mismo algoritmo en los cinco lenguajes, sin `unsafe`, sin instrucciones vectoriales escritas a mano y sin otro gestor de memoria. La tabla muestra el menor tiempo de 70 ejecuciones, y la prueba falla si dos lenguajes dan resultados distintos.

Una diferencia menor del 10 % dice poco. El lugar que ocupa una función dentro del programa cambia el resultado aunque su código sea el mismo: `fib` tarda entre 180 y 220 ms en Vela, y `shapes` tardaba 20 o 51 ms en C++. Por eso C++ alinea sus funciones con `-falign-functions=64`, que le da su buen resultado.

### Dónde Vela va por detrás {#behind}

Estas son las pruebas en las que otro lenguaje es al menos un 15 % más rápido.

| Prueba | Vela | El más rápido | Veces |
| --- | ---: | ---: | ---: |
| `graph` | 66,1 | 33,6 (Go) | 2,0 |
| `nbody` | 96,9 | 62,8 (Rust) | 1,5 |
| `closures` | 22,6 | 15,6 (Rust) | 1,4 |
| `matrix` | 26,4 | 19,6 (C++) | 1,3 |
| `spectral` | 40,3 | 31,6 (C#) | 1,3 |
| `levenshtein` | 35,2 | 27,7 (Rust) | 1,3 |

- `nbody` y `spectral`: C# también es más rápido que Vela aquí, y no comprueba los resultados reales. Parte de la diferencia es el precio de esas comprobaciones.
- `levenshtein`: Vela es más rápido que Go y C#. C++ y Rust no comprueban las sumas.
- `graph`: C# tarda lo mismo. Los dos usan el runtime de .NET.

### Memoria {#memory}

Megabytes, el máximo que tuvo cada programa. Un programa de Vela empieza en unos 8 MB porque incluye un recolector de basura.

| Prueba | Vela | C++ | Rust | Go | C# |
| --- | ---: | ---: | ---: | ---: | ---: |
| `fib` | 8 | **4** | 5 | 6 | 8 |
| `sieve` | 68 | **23** | 24 | 48 | 49 |
| `matrix` | 40 | **10** | 10 | 18 | 33 |
| `nbody` | 8 | **4** | 5 | 6 | 8 |
| `map` | 398 | 102 | **62** | 79 | 306 |
| `trees` | 37 | **12** | 13 | 19 | 37 |
| `fannkuch` | 8 | **4** | 5 | 6 | 8 |
| `spectral` | 8 | **4** | 5 | 6 | 8 |
| `mandelbrot` | 8 | **4** | 5 | 6 | 8 |
| `queens` | 8 | **4** | 5 | 6 | 8 |
| `quicksort` | 12 | **7** | 8 | 20 | 12 |
| `levenshtein` | 9 | **4** | 5 | 6 | 9 |
| `crc` | 12 | **7** | 8 | 20 | 12 |
| `shapes` | 8 | **4** | 5 | 6 | 8 |
| `graph` | 67 | **18** | 21 | 38 | 73 |
| `words` | 30 | **4** | 5 | 12 | 30 |
| `closures` | 9 | **4** | 5 | 7 | 10 |
| `sort` | 58 | **13** | 13 | 24 | 34 |
| `text` | 52 | 25 | **14** | 27 | 99 |

El recolector decide cuándo trabaja, así que `map`, `sieve` y `matrix` pueden usar un tercio más o menos en otra ejecución. También espera antes de devolver la memoria. Si un servidor tiene poca, pon un límite con [`DOTNET_GCHeapHardLimit`](https://learn.microsoft.com/es-es/dotnet/core/runtime-config/garbage-collector#heap-limit), cuyo valor es hexadecimal: `10000000` son 256 MB. El programa recoge la memoria más a menudo y falla si necesita más.

### El código {#code}

| Prueba | Qué hace | Código |
| --- | --- | --- |
| `fib` | Llama a una función recursiva 331 millones de veces | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L13) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L24) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L12) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L21) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L8) |
| `sieve` | Busca los primos hasta 20 millones | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L17) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L28) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L15) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L22) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L10) |
| `matrix` | Multiplica dos matrices de 512 × 512 | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L34) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L43) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L31) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L37) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L25) |
| `nbody` | Mueve cinco cuerpos que se atraen | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L68) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L69) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L60) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L63) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L54) |
| `map` | Escribe y lee números en un mapa | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L101) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L99) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L102) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L95) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L86) |
| `trees` | Crea y recorre muchos objetos pequeños | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L136) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L132) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L137) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L127) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L113) |
| `fannkuch` | Invierte las permutaciones de 10 números | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L144) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L140) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L144) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L135) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L121) |
| `spectral` | Calcula una norma con muchas divisiones | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L231) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L219) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L220) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L215) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L199) |
| `mandelbrot` | Repite un bucle corto de números reales | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L254) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L236) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L238) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L237) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L220) |
| `queens` | Coloca 12 reinas en un tablero | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L297) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L272) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L278) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L279) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L259) |
| `quicksort` | Ordena un arreglo con código del programa | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L329) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L303) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L313) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L310) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L285) |
| `levenshtein` | Compara dos secuencias de 5000 números | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L345) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L319) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L328) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L326) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L302) |
| `crc` | Calcula CRC-32 byte a byte | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L383) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L352) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L360) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L362) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L335) |
| `shapes` | Llama a métodos de una interfaz | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L439) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L409) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L410) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L396) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L354) |
| `graph` | Recorre un grafo hecho de listas | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L462) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L432) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L433) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L420) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L374) |
| `words` | Cuenta textos en un mapa | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L500) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L462) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L463) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L452) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L409) |
| `closures` | Llama a una función que recibe | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L526) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L541) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L486) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L477) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L472) |
| `sort` | Ordena 500 000 registros por dos campos | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L544) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L484) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L512) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L506) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L429) |
| `text` | Crea y lee un texto de 200 000 líneas | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L564) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L510) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L522) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L526) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L445) |

## Un servidor HTTP {#http}

Peticiones por segundo y, debajo, el tiempo en el que el 99 % de las peticiones tuvo respuesta. El servidor tenía 2 núcleos del procesador (4 hilos) y 64 conexiones preguntaban a la vez.

| Petición | Vela | Go | Rust | C# |
| --- | ---: | ---: | ---: | ---: |
| Texto corto | 171 285<br>1,50 ms | 161 162<br>1,80 ms | 133 744<br>3,65 ms | **177 713**<br>1,50 ms |
| Lista en JSON | **152 874**<br>1,50 ms | 105 124<br>3,09 ms | 111 076<br>4,22 ms | 143 263<br>1,06 ms |
| Parte de la dirección | **184 568**<br>1,50 ms | 160 081<br>1,96 ms | 132 046<br>3,65 ms | 183 282<br>1,05 ms |
| JSON de entrada y salida | **168 447**<br>1,00 ms | 122 202<br>2,60 ms | 115 472<br>4,21 ms | 154 506<br>1,05 ms |

Go usa `net/http`, Rust usa axum y C# usa ASP.NET Core. Vela funciona sobre el mismo servidor que C#, así que una diferencia entre esos dos está en el código que lo rodea. La prueba solo se hizo en Windows, y Go y Rust suelen compararse en Linux. Mide en tu propio sistema antes de decidir.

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
git clone --branch v0.11.0 https://github.com/stescobedo92/VelaMiniCompiler.git
cd VelaMiniCompiler
node benchmarks/languages/run.mjs --rounds 7 --memory yes
```

Estos resultados son de un Intel Core i9-12900K con Windows 11, en sus núcleos rápidos y con el equipo casi en reposo. Los compiladores fueron clang 22.1.3, rustc 1.99.1, Go 1.27.5 y el SDK de .NET 10.0.405, todos optimizando para velocidad. Las [instrucciones](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/README.md) explican las opciones y la prueba HTTP.
