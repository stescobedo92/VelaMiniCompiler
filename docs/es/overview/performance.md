---
title: Rendimiento
description: Vela comparado con C++, Rust, Go y C# en diecinueve programas y un servidor HTTP, con el código y el comando para repetirlo.
---

# Rendimiento

En estas pruebas Vela 0.9.1 es un poco más rápido que Go y C#, está cerca de C++ y es más lento que Rust. Comprueba cada número entero, índice y resultado real mientras se ejecuta, y usa más memoria que C++, Rust y Go. Esta página muestra todos los resultados, también aquellos en los que Vela pierde.

Estas pruebas usan un núcleo. Vela 0.10.0 también puede [repartir un bucle entre varios núcleos](../guides/parallel#speed). C++, Rust, Go y C# también pueden hacerlo, así que esos tiempos no están en esta comparación.

| Tiempo de Vela comparado con | Las 19 pruebas | Sin `map` ni `trees` |
| --- | ---: | ---: |
| C++ | 7 % menos | 8 % más |
| Rust | 8 % más | 18 % más |
| Go | 5 % menos | 5 % menos |
| C# | 9 % menos | 10 % menos |

Cada número es la media geométrica, así que todas las pruebas cuentan igual. `map` y `trees` miden el mapa de la biblioteca estándar y el reparto de memoria más que el compilador, y C++ y Rust pueden usar otros más rápidos. Por eso la segunda columna las deja fuera.

## Diecinueve programas {#programs}

Milisegundos, así que menos es mejor. El más rápido está en negrita.

| Prueba | Vela | C++ | Rust | Go | C# |
| --- | ---: | ---: | ---: | ---: | ---: |
| `fib` | **187,5** | 223,7 | 225,1 | 318,1 | 233,9 |
| `sieve` | 60,1 | 60,8 | 59,2 | **55,2** | 63,7 |
| `matrix` | 25,3 | **19,5** | 20,0 | 41,7 | 67,5 |
| `nbody` | 97,9 | 75,4 | **63,0** | 107,5 | 70,4 |
| `map` | 141,7 | 534,0 | 174,9 | 178,3 | **140,6** |
| `trees` | 62,7 | 222,0 | 229,3 | **59,0** | 63,3 |
| `fannkuch` | **128,7** | 132,5 | 138,4 | 143,2 | 136,5 |
| `spectral` | 40,5 | 32,2 | 32,5 | **31,9** | 32,3 |
| `mandelbrot` | 47,5 | 41,8 | **41,5** | 42,6 | 45,4 |
| `queens` | 35,9 | 37,2 | 33,5 | **32,1** | 34,5 |
| `quicksort` | 66,8 | 59,4 | 63,8 | **58,8** | 63,1 |
| `levenshtein` | 35,1 | 29,9 | **27,7** | 51,4 | 49,5 |
| `crc` | 66,1 | 62,1 | 65,8 | **58,3** | 65,7 |
| `shapes` | 18,3 | 21,7 | 23,7 | 53,6 | **16,5** |
| `graph` | 67,8 | 50,6 | 41,1 | **32,1** | 66,0 |
| `words` | 41,0 | **35,1** | 55,3 | 44,4 | 41,1 |
| `closures` | 22,4 | **15,6** | **15,6** | 19,3 | 31,0 |
| `sort` | 31,4 | 37,7 | **14,3** | 47,7 | 68,0 |
| `text` | 40,7 | 47,8 | 21,5 | **20,4** | 32,4 |

Cada programa tiene el mismo algoritmo en los cinco lenguajes, sin `unsafe`, sin instrucciones vectoriales escritas a mano y sin otro gestor de memoria. La tabla muestra el menor tiempo de 35 ejecuciones, y la prueba falla si dos lenguajes dan resultados distintos.

Una diferencia menor del 10 % dice poco. El lugar que ocupa una función dentro del programa cambia el resultado aunque su código sea el mismo: `fib` tarda entre 180 y 220 ms en Vela, y `shapes` tardaba 20 o 51 ms en C++. Por eso C++ alinea sus funciones con `-falign-functions=64`, que le da su buen resultado.

### Dónde Vela va por detrás {#behind}

Estas son las pruebas en las que otro lenguaje es al menos un 15 % más rápido.

| Prueba | Vela | El más rápido | Veces |
| --- | ---: | ---: | ---: |
| `sort` | 31,4 | 14,3 (Rust) | 2,2 |
| `graph` | 67,8 | 32,1 (Go) | 2,1 |
| `text` | 40,7 | 20,4 (Go) | 2,0 |
| `nbody` | 97,9 | 63,0 (Rust) | 1,6 |
| `closures` | 22,4 | 15,6 (C++) | 1,4 |
| `matrix` | 25,3 | 19,5 (C++) | 1,3 |
| `spectral` | 40,5 | 31,9 (Go) | 1,3 |
| `levenshtein` | 35,1 | 27,7 (Rust) | 1,3 |
| `words` | 41,0 | 35,1 (C++) | 1,2 |

- `sort`: Vela es más rápido que C++, Go y C#, porque [ordena los números que compara la función](#sort). Rust es aún más rápido. Su lista contiene los registros, y una lista de Vela contiene referencias a ellos.
- `text`: Rust y Go leen una parte de un texto sin copiarla. Vela crea un texto nuevo por cada línea y cada campo.
- `nbody` y `spectral`: C# también es más rápido que Vela aquí, y no comprueba los resultados reales. Parte de la diferencia es el precio de esas comprobaciones.
- `levenshtein`: Vela es más rápido que Go y C#. C++ y Rust no comprueban las sumas.
- `graph`: C# tarda lo mismo. Los dos usan el runtime de .NET.

### Memoria {#memory}

Megabytes, el máximo que tuvo cada programa. Un programa de Vela empieza en unos 8 MB porque incluye un recolector de basura.

| Prueba | Vela | C++ | Rust | Go | C# |
| --- | ---: | ---: | ---: | ---: | ---: |
| `fib` | 8 | **4** | 5 | 6 | 8 |
| `sieve` | 54 | **24** | 24 | 48 | 69 |
| `matrix` | 33 | **10** | 10 | 18 | 33 |
| `nbody` | 8 | **4** | 5 | 6 | 8 |
| `map` | 306 | 102 | **62** | 83 | 393 |
| `trees` | 37 | **12** | 13 | 19 | 37 |
| `fannkuch` | 8 | **4** | 5 | 6 | 8 |
| `spectral` | 9 | **4** | 5 | 6 | 8 |
| `mandelbrot` | 8 | **4** | 5 | 6 | 8 |
| `queens` | 8 | **4** | 5 | 6 | 8 |
| `quicksort` | 13 | **8** | 8 | 20 | 13 |
| `levenshtein` | 9 | **4** | 5 | 7 | 9 |
| `crc` | 13 | **8** | 8 | 20 | 12 |
| `shapes` | 9 | **4** | 5 | 7 | 9 |
| `graph` | 68 | **18** | 22 | 46 | 71 |
| `words` | 30 | **4** | 5 | 13 | 30 |
| `closures` | 9 | **4** | 5 | 7 | 10 |
| `sort` | 86 | **13** | 13 | 30 | 34 |
| `text` | 83 | 25 | **14** | 32 | 99 |

El recolector también espera antes de devolver la memoria. Si un servidor tiene poca, pon un límite con [`DOTNET_GCHeapHardLimit`](https://learn.microsoft.com/es-es/dotnet/core/runtime-config/garbage-collector#heap-limit), cuyo valor es hexadecimal: `10000000` son 256 MB. El programa recoge la memoria más a menudo y falla si necesita más.

### El código {#code}

| Prueba | Qué hace | Código |
| --- | --- | --- |
| `fib` | Llama a una función recursiva 331 millones de veces | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/vela/src/main.vela#L13) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/cpp/main.cpp#L24) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/rust/main.rs#L12) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/go/main.go#L21) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/csharp/Program.cs#L8) |
| `sieve` | Busca los primos hasta 20 millones | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/vela/src/main.vela#L17) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/cpp/main.cpp#L28) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/rust/main.rs#L15) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/go/main.go#L22) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/csharp/Program.cs#L10) |
| `matrix` | Multiplica dos matrices de 512 × 512 | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/vela/src/main.vela#L34) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/cpp/main.cpp#L43) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/rust/main.rs#L31) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/go/main.go#L37) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/csharp/Program.cs#L25) |
| `nbody` | Mueve cinco cuerpos que se atraen | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/vela/src/main.vela#L68) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/cpp/main.cpp#L69) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/rust/main.rs#L60) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/go/main.go#L63) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/csharp/Program.cs#L54) |
| `map` | Escribe y lee números en un mapa | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/vela/src/main.vela#L101) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/cpp/main.cpp#L99) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/rust/main.rs#L102) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/go/main.go#L95) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/csharp/Program.cs#L86) |
| `trees` | Crea y recorre muchos objetos pequeños | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/vela/src/main.vela#L136) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/cpp/main.cpp#L132) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/rust/main.rs#L137) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/go/main.go#L127) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/csharp/Program.cs#L113) |
| `fannkuch` | Invierte las permutaciones de 10 números | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/vela/src/main.vela#L144) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/cpp/main.cpp#L140) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/rust/main.rs#L144) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/go/main.go#L135) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/csharp/Program.cs#L121) |
| `spectral` | Calcula una norma con muchas divisiones | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/vela/src/main.vela#L231) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/cpp/main.cpp#L219) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/rust/main.rs#L220) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/go/main.go#L215) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/csharp/Program.cs#L199) |
| `mandelbrot` | Repite un bucle corto de números reales | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/vela/src/main.vela#L254) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/cpp/main.cpp#L236) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/rust/main.rs#L238) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/go/main.go#L237) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/csharp/Program.cs#L220) |
| `queens` | Coloca 12 reinas en un tablero | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/vela/src/main.vela#L297) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/cpp/main.cpp#L272) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/rust/main.rs#L278) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/go/main.go#L279) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/csharp/Program.cs#L259) |
| `quicksort` | Ordena un arreglo con código del programa | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/vela/src/main.vela#L329) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/cpp/main.cpp#L303) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/rust/main.rs#L313) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/go/main.go#L310) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/csharp/Program.cs#L285) |
| `levenshtein` | Compara dos secuencias de 5000 números | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/vela/src/main.vela#L345) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/cpp/main.cpp#L319) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/rust/main.rs#L328) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/go/main.go#L326) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/csharp/Program.cs#L302) |
| `crc` | Calcula CRC-32 byte a byte | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/vela/src/main.vela#L383) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/cpp/main.cpp#L352) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/rust/main.rs#L360) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/go/main.go#L362) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/csharp/Program.cs#L335) |
| `shapes` | Llama a métodos de una interfaz | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/vela/src/main.vela#L439) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/cpp/main.cpp#L409) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/rust/main.rs#L410) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/go/main.go#L396) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/csharp/Program.cs#L354) |
| `graph` | Recorre un grafo hecho de listas | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/vela/src/main.vela#L462) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/cpp/main.cpp#L432) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/rust/main.rs#L433) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/go/main.go#L420) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/csharp/Program.cs#L374) |
| `words` | Cuenta textos en un mapa | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/vela/src/main.vela#L500) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/cpp/main.cpp#L462) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/rust/main.rs#L463) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/go/main.go#L452) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/csharp/Program.cs#L409) |
| `closures` | Llama a una función que recibe | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/vela/src/main.vela#L526) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/cpp/main.cpp#L541) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/rust/main.rs#L486) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/go/main.go#L477) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/csharp/Program.cs#L472) |
| `sort` | Ordena 500 000 registros por dos campos | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/vela/src/main.vela#L544) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/cpp/main.cpp#L484) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/rust/main.rs#L512) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/go/main.go#L506) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/csharp/Program.cs#L429) |
| `text` | Crea y lee un texto de 200 000 líneas | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/vela/src/main.vela#L564) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/cpp/main.cpp#L510) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/rust/main.rs#L522) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/go/main.go#L526) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/csharp/Program.cs#L445) |

## Un servidor HTTP {#http}

Peticiones por segundo y, debajo, el tiempo en el que el 99 % de las peticiones tuvo respuesta. El servidor tenía 2 núcleos del procesador (4 hilos) y 64 conexiones preguntaban a la vez.

| Petición | Vela | Go | Rust | C# |
| --- | ---: | ---: | ---: | ---: |
| Texto corto | 171 285<br>1,50 ms | 161 162<br>1,80 ms | 133 744<br>3,65 ms | **177 713**<br>1,50 ms |
| Lista en JSON | **152 874**<br>1,50 ms | 105 124<br>3,09 ms | 111 076<br>4,22 ms | 143 263<br>1,06 ms |
| Parte de la dirección | **184 568**<br>1,50 ms | 160 081<br>1,96 ms | 132 046<br>3,65 ms | 183 282<br>1,05 ms |
| JSON de entrada y salida | **168 447**<br>1,00 ms | 122 202<br>2,60 ms | 115 472<br>4,21 ms | 154 506<br>1,05 ms |

Go usa `net/http`, Rust usa axum y C# usa ASP.NET Core. Vela funciona sobre el mismo servidor que C#, así que una diferencia entre esos dos está en el código que lo rodea. La prueba solo se hizo en Windows, y Go y Rust suelen compararse en Linux. Mide en tu propio sistema antes de decidir.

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
git clone --branch v0.9.1 https://github.com/stescobedo92/VelaMiniCompiler.git
cd VelaMiniCompiler
node benchmarks/languages/run.mjs --rounds 7 --memory yes
```

Estos resultados son de un Intel Core i9-12900K con Windows 11, en sus núcleos rápidos y con el equipo casi en reposo. Los compiladores fueron clang 22.1.3, rustc 1.99.1, Go 1.27.5 y el SDK de .NET 10.0.405, todos optimizando para velocidad. Las [instrucciones](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.1/benchmarks/languages/README.md) explican las opciones y la prueba HTTP.
