---
title: Performance
description: Vela compared with C++, Rust, Go and C# in thirty-three programs and an HTTP server, with the code and the command to repeat it.
---

# Performance

On average in the nineteen tests that we use to improve the compiler, Vela 0.14.0 is faster than C++, Rust, Go and C#. In [fourteen other programs](#general), it takes 34% more time than C++, 34% more than Rust and 13% more than Go, and about the same as C#. It checks every whole number, index and real result while it runs, and it uses more memory than C++, Rust and Go. This page has all the results, also those in which Vela loses.

To measure your own application, see [Measure and improve performance](../guides/performance-tuning). The guide shows how to read a profile, reserve space for lists and maps, and compare latency and memory before and after a change.

These tests use one core and normal loops. Vela can also [divide a loop between several cores](../guides/parallel#speed) and [compute four numbers at a time](../guides/simd#speed). The other languages can do it too, so those times are not in this comparison.

| Time of Vela compared with | The 19 tests | Without `map` and `trees` |
| --- | ---: | ---: |
| C++ | 36% less | 30% less |
| Rust | 27% less | 23% less |
| Go | 35% less | 38% less |
| C# | 37% less | 40% less |

Each number is the geometric mean, so every test counts the same. `map` and `trees` measure the hash map of the standard library and the allocator more than the compiler, and C++ and Rust can use faster ones. That is why the second column leaves them out.

## Nineteen programs {#programs}

Milliseconds, so less is better. The fastest one is in bold.

| Test | Vela | C++ | Rust | Go | C# |
| --- | ---: | ---: | ---: | ---: | ---: |
| `fib` | **188.5** | 207.3 | 206.6 | 310.4 | 226.0 |
| `sieve` | 56.2 | 57.1 | 55.5 | **52.9** | 59.2 |
| `matrix` | **16.9** | 18.8 | 19.1 | 39.7 | 64.5 |
| `nbody` | 63.6 | 73.5 | **60.7** | 105.2 | 68.1 |
| `map` | **118.2** | 476.9 | 154.0 | 158.8 | 118.8 |
| `trees` | 57.0 | 197.7 | 199.3 | **56.0** | 56.9 |
| `fannkuch` | **129.0** | 130.4 | 133.7 | 137.8 | 132.9 |
| `spectral` | **27.4** | 31.5 | 31.6 | 31.1 | 31.4 |
| `mandelbrot` | **31.0** | 40.4 | 40.2 | 40.7 | 44.1 |
| `queens` | 34.9 | 35.9 | 32.6 | **31.0** | 33.9 |
| `quicksort` | 64.5 | 58.5 | 62.6 | **57.6** | 61.5 |
| `levenshtein` | **15.3** | 29.1 | 26.9 | 49.2 | 48.5 |
| `crc` | **18.4** | 60.0 | 63.7 | 56.3 | 64.3 |
| `shapes` | 17.9 | 21.1 | 23.4 | 51.7 | **16.4** |
| `graph` | **24.8** | 48.9 | 39.7 | 30.4 | 56.1 |
| `words` | **33.6** | 34.4 | 54.6 | 42.7 | 39.2 |
| `closures` | **8.6** | 15.0 | 15.6 | 19.5 | 30.3 |
| `sort` | 14.8 | 36.8 | **13.9** | 46.0 | 61.7 |
| `text` | **15.7** | 46.3 | 21.0 | 20.1 | 30.3 |

Each program has the same algorithm in the five languages, without `unsafe`, vector instructions written by hand or another allocator. The table has the least time of 70 runs, and the test fails if two languages give different results.

A difference below 10% says little. The place of a function inside the program changes a result, also when its code is the same: `fib` takes between 180 and 220 ms in Vela, and `shapes` took 20 or 51 ms in C++. That is why C++ aligns its functions with `-falign-functions=64`, which gives its good result.

### Where Vela is behind {#behind}

In twelve tests, Vela is the fastest. In the other seven, another language takes less time:

| Test | Vela | The fastest | How much more time Vela takes |
| --- | ---: | ---: | ---: |
| `queens` | 34.9 | 31.0 (Go) | 13% |
| `quicksort` | 64.5 | 57.6 (Go) | 12% |
| `shapes` | 17.9 | 16.4 (C#) | 9% |
| `sieve` | 56.2 | 52.9 (Go) | 6% |
| `sort` | 14.8 | 13.9 (Rust) | 6% |
| `nbody` | 63.6 | 60.7 (Rust) | 5% |
| `trees` | 57.0 | 56.0 (Go) | 2% |

Except in `queens` and `quicksort`, the difference is smaller than the 10% that the place of a function can change.

### Memory {#memory}

Megabytes, the most that each program had. A Vela program starts at about 8 MB because it includes a garbage collector.

| Test | Vela | C++ | Rust | Go | C# |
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

The collector decides when it works, so `map`, `sieve` and `matrix` can use a third more or less in another run. It also waits before it returns memory. If a server has little memory, set a limit with [`DOTNET_GCHeapHardLimit`](https://learn.microsoft.com/en-us/dotnet/core/runtime-config/garbage-collector#heap-limit), whose value is hexadecimal: `10000000` is 256 MB. The program collects more often, and fails if it needs more.

### The code {#code}

| Test | What it does | Code |
| --- | --- | --- |
| `fib` | Calls a recursive function 331 million times | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L13) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L24) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L12) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L21) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L8) |
| `sieve` | Finds the primes up to 20 million | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L17) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L28) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L15) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L22) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L10) |
| `matrix` | Multiplies two matrices of 512 × 512 | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L34) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L43) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L31) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L37) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L25) |
| `nbody` | Moves five objects that attract each other | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L68) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L69) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L60) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L63) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L54) |
| `map` | Writes and reads numbers in a hash map | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L101) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L99) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L102) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L95) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L86) |
| `trees` | Creates and visits many small objects | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L136) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L132) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L137) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L127) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L113) |
| `fannkuch` | Reverses the permutations of 10 numbers | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L144) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L140) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L144) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L135) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L121) |
| `spectral` | Computes a norm with many divisions | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L231) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L219) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L220) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L215) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L199) |
| `mandelbrot` | Repeats a short loop of real numbers | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L254) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L236) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L238) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L237) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L220) |
| `queens` | Places 12 queens on a chessboard | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L297) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L272) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L278) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L279) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L259) |
| `quicksort` | Sorts an array with code of the program | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L329) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L303) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L313) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L310) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L285) |
| `levenshtein` | Compares two sequences of 5000 numbers | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L345) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L319) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L328) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L326) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L302) |
| `crc` | Computes CRC-32, one byte at a time | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L383) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L352) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L360) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L362) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L335) |
| `shapes` | Calls methods of an interface | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L439) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L409) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L410) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L396) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L354) |
| `graph` | Visits a graph made of lists | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L462) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L432) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L433) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L420) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L374) |
| `words` | Counts texts in a hash map | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L500) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L462) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L463) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L452) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L409) |
| `closures` | Calls a function that it receives | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L526) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L541) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L486) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L477) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L472) |
| `sort` | Sorts 500,000 records by two fields | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L544) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L484) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L512) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L506) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L429) |
| `text` | Creates and reads a text of 200,000 lines | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/vela/src/main.vela#L564) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/cpp/main.cpp#L510) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/rust/main.rs#L522) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/go/main.go#L526) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/csharp/Program.cs#L445) |

## Fourteen other programs {#general}

The optimizer was written with the nineteen tests above in view, so they are a good case for Vela. These fourteen were written later, to know what happens with other programs. We look for causes in them too, but each improvement is written with another example, and these only say whether it works.

| Time of Vela compared with | The 14 programs |
| --- | ---: |
| C++ | 34% more |
| Rust | 34% more |
| Go | 13% more |
| C# | 2% more |

Milliseconds, the least of 75 runs:

| Test | Vela | C++ | Rust | Go | C# |
| --- | ---: | ---: | ---: | ---: | ---: |
| `json` | 12.6 | **7.7** | 8.1 | 9.2 | 10.6 |
| `dijkstra` | 16.8 | 12.4 | **7.3** | 12.5 | 16.3 |
| `life` | 52.6 | **29.3** | 47.7 | 43.1 | 42.3 |
| `lz` | 16.5 | 15.4 | 13.7 | **13.5** | 14.2 |
| `vm` | 32.3 | **21.0** | 27.6 | 27.5 | 25.6 |
| `bigint` | 10.9 | 6.6 | 6.3 | **5.1** | 6.5 |
| `hash32` | 19.7 | 8.9 | **8.8** | 10.0 | 11.4 |
| `kruskal` | **14.0** | 31.8 | 15.1 | 43.7 | 39.6 |
| `bst` | 27.9 | 33.1 | 35.3 | **26.1** | 27.1 |
| `knapsack` | 10.4 | **4.3** | 7.6 | 12.1 | 7.5 |
| `lu` | 7.0 | **5.7** | **5.7** | 11.0 | 15.9 |
| `logs` | 16.3 | 22.6 | 19.2 | **13.0** | 24.8 |
| `collatz` | 69.9 | **29.1** | 29.6 | 48.4 | 47.6 |
| `rpn` | 24.7 | 19.9 | 22.8 | **19.5** | 27.6 |

| Test | What it does |
| --- | --- |
| `json` | Creates a JSON text of 80,000 objects and reads it with its own parser |
| `dijkstra` | Finds the cheapest paths of a grid with its own heap |
| `life` | Runs 200 steps of the game of life |
| `lz` | Compresses a million numbers and restores them |
| `vm` | Interprets a small program, one instruction at a time |
| `bigint` | Computes the factorial of 5000 with a list of `Long` |
| `hash32` | Mixes blocks with the operations of SHA-256 |
| `kruskal` | Finds the cheapest tree of a graph with 400,000 edges |
| `bst` | Adds 200,000 keys to a binary search tree |
| `knapsack` | Fills a knapsack with the most valuable objects |
| `lu` | Factors a matrix of 450 × 450 |
| `logs` | Reads 100,000 lines and adds them up by user |
| `collatz` | Follows the Collatz sequence of 300,000 numbers |
| `rpn` | Evaluates an expression made of enum cases |

There are three main reasons:

- **The checks of whole numbers.** In `bigint` they are most of the difference, and in `collatz` and `life` a part of it.
- **Additions that lose the high bits.** `hash32` uses them, with 32 bits, in the other languages. Vela does not have them, so its program uses `Long`, shifts and a mask.
- **Loops that other compilers recognize.** In `knapsack`, C++ computes several numbers at once. In `dijkstra`, Rust avoids a jump that the processor cannot predict.

The table has the times of the compiler of 0.14.0. The programs were added later, so they are in the `master` branch:

```console
git clone https://github.com/stescobedo92/VelaMiniCompiler.git
cd VelaMiniCompiler
node benchmarks/languages/run.mjs --suite general --rounds 15 --warmup 1 --memory yes
```

The command uses the `vela` that you have installed. With `--vela` you can write another one. If the processor has fast and slow cores, add `--cores` with a mask of the fast ones, such as `5555` in ours. The computer is the one of the [other tests](#repeat). The compilers were clang 22.1.3, rustc 1.101.0, Go 1.27.5 and the .NET SDK 10.0.405. The [complete results](https://github.com/stescobedo92/VelaMiniCompiler/blob/master/benchmarks/languages/results/phase1/README.md) compare the medians instead of the least times, so their averages are a little different. They also have the nineteen tests again: `map` takes 71 ms and 137 MB there, because the table above is from before the last changes of 0.14.0 in maps. Most of the other times are similar.

## An HTTP server {#http}

Requests per second, and below them the time in which 99% of the requests had an answer. The server had 2 processor cores (4 threads), and 64 connections asked at the same time.

| Request | Vela | Go | Rust | C# |
| --- | ---: | ---: | ---: | ---: |
| Short text | 171,285<br>1.50 ms | 161,162<br>1.80 ms | 133,744<br>3.65 ms | **177,713**<br>1.50 ms |
| List as JSON | **152,874**<br>1.50 ms | 105,124<br>3.09 ms | 111,076<br>4.22 ms | 143,263<br>1.06 ms |
| Part of the path | **184,568**<br>1.50 ms | 160,081<br>1.96 ms | 132,046<br>3.65 ms | 183,282<br>1.05 ms |
| JSON in and out | **168,447**<br>1.00 ms | 122,202<br>2.60 ms | 115,472<br>4.21 ms | 154,506<br>1.05 ms |

Go uses `net/http`, Rust uses axum and C# uses ASP.NET Core. Vela runs on the same server as C#, so a difference between those two is in the code around it. The test ran on Windows only, and Go and Rust are usually compared on Linux. Measure on your own system before you decide.

## After 0.14 {#after-0-14}

These changes are in the repository and will be in the next version. They are for loops whose path depends on the data.

A processor starts the code after a condition before it knows the result. When it guesses wrong, it throws that work away, and that costs as much as several iterations of a short loop. In `quicksort` and `queens` it guessed wrong very often, and that was most of the time.

- **Several elements in one comparison.** `while a[i] < pivot { i += 1; }` only moves an index. The program compares four or more elements at once and goes directly to the one that ends the loop.
- **One jump for several elements.** `!used[c] && !left[row + c] && !right[row - c + n]` had a jump for each element. When the program has seen that all of them exist, it reads them and jumps once.
- **An index that was already read.** After `a[i]`, the program knows that `i` is not negative and that `i + 1` fits in an `Int`, so `i += 1` has no check.

The first two do more work to have fewer jumps, so they are only faster when the processor guesses wrong. That depends on the data, so the compiler writes two versions of the loop, the new one and the same as before, and the program chooses while it runs:

- With several elements in one comparison, it looks at 128 iterations of the new version. If the processor would guess them well, the loop goes back to the version of before, and tries again later.
- With one jump for several elements, the loop starts with the version of before. After 131,072 iterations, the program measures some thousands of iterations of each version with the clock and goes on with the faster one. It measures again later, because the data can change. A loop of 65,536 iterations or more does not wait: the program looks at 128 iterations.

Each thread chooses for itself. The choice changes the time and never the result.

Every check that can fail is still there. If an element does not exist, the normal code reports it, with the same message, the same line and the same value of the index as before.

| Change | What it needs |
| --- | --- |
| Several elements in one comparison | A `while` that only adds or subtracts 1, inside another loop with 256 elements or more in front of it. Its condition compares the element of an `Array` or a `List` with a value that does not change, and can also have the limit of the index. The elements are `Bool` or whole numbers other than `Decimal`. It needs an x64 processor |
| One jump for several elements | Three or four elements of `Array` joined with `&&` or `||` inside a loop. Their indexes do not change, or move one element in each iteration |
| An index that was already read | An `Int` variable |

The loop with two versions cannot have `break`, `return`, a real number or another loop that does more than move an index, and the condition of a `while` cannot call functions. The function cannot be generic or `async`, or have lambdas. Without those conditions, the loop is the same as before.

These cases take longer than before:

- A loop of 5 to 10 iterations that starts very often takes about 5% more time, because it looks each time at which version to use.
- A function that has one of these loops, but usually ends before it, takes up to one nanosecond more for each call.

A function that calls itself inside one of these loops also takes more memory of the stack in each call: in a test, the stack was enough for 50,000 calls and not for 80,000.

## From 0.13 to 0.14 {#from-0-13}

Three programs changed. The other tests differ by 5% or less, which is what the place of a function can change. The code of the programs is the same.

| Test | 0.13.0 | 0.14.0 | Time |
| --- | ---: | ---: | ---: |
| `crc` | 63.6 | 17.8 | -72% |
| `closures` | 17.3 | 8.6 | -50% |
| `graph` | 33.5 | 23.9 | -29% |

- **Eight steps of a table at once.** In `crc`, each step reads a table in a place that depends on the step before, so the processor has to wait. Now the program looks at the table before it starts. If the table allows joining steps, as the ones of CRC do, it does eight at a time. With any other table it does the steps one by one.
- **Two results of a function at once.** `closures` adds what a function that it receives returns. The program computes the results two at a time when no operation of the function can fail with those numbers.
- **Lists inside another list.** `graph` has a list with the neighbors of each node, and all of them are inside another list. Before, each one was an object of its own. Now the outer list has the size and the elements of each one, so the program waits for the memory once less in each node.
- **Collections that are used again.** If each iteration of a loop creates an array or a list of numbers, the program empties the ones of the iteration before instead of creating others.

Every check is still there. If a number or an index can fail, the program does those steps one by one, and the failure has the same message and the same line as before.

In `crc`, the other languages do the steps one by one, because that is the code of the test. In any of them you can write by hand a version that does eight at a time.

Each change needs the program to meet some conditions. If it does not, the program works as before.

| Change | What it needs |
| --- | --- |
| Steps of a table | `x = (x >> 8) ^ table[(x ^ item) & 255]` in a loop of at least 16 elements. The steps are joined from 8,192 |
| Results two at a time | A sum of `Int` or `Long` with at least 64 elements that are not negative, and a function with `+`, `-`, `*`, operations with bits, and `/` or `%` by a fixed number |
| Lists inside another list | A variable that does not leave its function and uses the lists only with `append`, `pop`, `clear`, `copy`, `count` and `for`. Reading `lists[i][j]` or passing one of the lists to another function makes them objects |
| Collections that are used again | Arrays and lists of numbers or `Bool` that do not leave their iteration. They use memory until the function ends |

Very small matrices improve too. In 0.13, a product of matrices of 4 × 4 took about 10% more time than in 0.12, and now it takes 9% less. From 8 × 8 to 12 × 12 it takes up to 5% more time than in 0.13, but less than in 0.12.

## From 0.12 to 0.13 {#from-0-12}

Four programs changed. The other tests differ by 10% or less, which is what the place of a function or the garbage collector can change. The code of the programs is the same.

| Test | 0.12.0 | 0.13.0 | Time |
| --- | ---: | ---: | ---: |
| `levenshtein` | 34.6 | 15.2 | -56% |
| `matrix` | 25.8 | 16.1 | -38% |
| `mandelbrot` | 47.2 | 30.3 | -36% |
| `spectral` | 39.0 | 27.3 | -30% |

- **Four rows in one pass.** `matrix` adds a row of numbers to the same result once per iteration. Now four iterations go together, so the program reads and writes the result once instead of four times.
- **Two divisions at once.** `spectral` adds many divisions. The program computes them two at a time and adds them in the order of your code, so the sum has the same digits.
- **Rows that use the element before.** `levenshtein` takes the smallest of three numbers, and one of them is the result of the iteration before. The program computes four results at a time.
- **Two pixels at once.** `mandelbrot` repeats a short `while` for each pixel. Two iterations of the outer loop advance together until one of them ends, and then each one finishes alone.

Every check is still there. If one of those results is infinite, undefined or too large, the program repeats that part one iteration at a time. The failure has the same message and the same line as before, and the arrays have the same values.

These changes need simple loops: numbers, operations and functions that only return an expression. The first two work with `Array` and `List`, and the third one with `Array`. `matrix` needs rows of at least eight `Double`. On a processor without vector instructions, or with fewer iterations, the loop works as before. A product of matrices of 4 × 4 takes up to 9% more time, which [0.14](#from-0-13) corrects, and one of 8 × 8 takes 14% less.

## From 0.11 to 0.12 {#from-0-11}

Three programs changed. The other tests differ by 8% or less, which is what the place of a function can change. The code of the programs is the same.

| Test | 0.11.0 | 0.12.0 | Time |
| --- | ---: | ---: | ---: |
| `graph` | 59.8 | 36.4 | -39% |
| `nbody` | 95.0 | 64.3 | -32% |
| `closures` | 22.2 | 17.6 | -21% |

- **One check for many iterations.** `nbody` changes the `Double` fields of the objects of a list. A loop like this one makes 64 iterations and then checks all their results together. If a result is infinite or undefined, or an index is wrong, the program gives the objects their values back and repeats those iterations one by one. The failure has the same message, the same line and the same values in the objects as before. When two fields that are next to each other have the same operation, the program computes both at once.
- **Lists that arrive before their use.** `graph` takes from a list the number of the next list to read. The program asks the memory for the lists of the next iterations while it works on the current one.
- **Sums that always fit.** `closures` adds a small number in each iteration. When the largest possible result fits in the type of the variable, the sum has no check.

The first change needs a `for` over a range with another loop inside, at least 32 iterations, and objects whose class is not generic. A loop that calls a function other than those of `vela.core.math`, or that contains an `if`, checks each result as before.

## From 0.10 to 0.11 {#from-0-10}

Three programs changed. The other tests differ by 5% or less, which is what the place of a function can change. The code of the programs is the same.

| Test | 0.10.0 | 0.11.0 | Time |
| --- | ---: | ---: | ---: |
| `text` | 36.8 | 17.4 | -53% |
| `sort` | 27.5 | 14.8 | -46% |
| `words` | 41.0 | 33.9 | -17% |

`sort` needs 58 MB instead of 86, and `text` needs 53 MB instead of 86.

- **Records inside the list.** A list of small records contains their fields, one record after the other. Before, it contained references, and the program had to look for each object in memory. A record is small when it has up to four fields, 32 bytes and two references, and does not contain itself. You write it as before.
- **Parts of a text.** `text.split`, `text.lines`, `text.slice` and `text.trim` return a part of the original text without copying it, when your program only reads it. If you keep the part in a list, a map or a field, the program creates its own text, so a small part never keeps a large text in memory.
- **Sums in a map.** `counts[word] = counts.get_or(word, 0) + 1` and `counts[word] += 1` search the key once.

These programs use no vector types. To write a program that does, see [Compute four numbers at a time](../guides/simd#speed).

## From 0.9.0 to 0.9.1 {#patch}

Two programs changed, and the other tests take the same time.

| Test | 0.9.0 | 0.9.1 | Time |
| --- | ---: | ---: | ---: |
| `levenshtein` | 59.6 | 35.3 | -41% |
| `sort` | 57.2 | 35.5 | -38% |

### Sorting records {#sort}

This function compares two numbers of each record:

```vela
sales.sort_with(fn(a: Sale, b: Sale) -> Int {
    if a.total != b.total { return b.total - a.total; }
    return a.id - b.id;
});
```

The compiler tries every order that the numbers can have, and finds that it sorts by `total` from the largest to the smallest, and then by `id`. The program reads those numbers once and sorts them as whole numbers. It works with up to three numbers, dates or moments, however you write the function. A list with fewer than 192 elements, a subtraction that could overflow or a `NaN` still uses the function.

### Loops that read the element before {#loops}

A loop over an `Array<Int>` or an `Array<Long>` that reads `row[j]` and `row[j - 1]` keeps the element for the next iteration instead of reading it again. The program first makes sure that the arrays of the loop are different ones. Inside a loop, `math.min`, `math.max` and `if x < best { best = x; }` have no jump when each iteration has its own `best`.

## From 0.8.1 to 0.9.0 {#before}

The seventeen programs that 0.8.1 also compiles take 58% less time on average.

| Test | 0.8.1 | 0.9.0 | Time |
| --- | ---: | ---: | ---: |
| `fib` | 396.5 | 185.7 | -53% |
| `sieve` | 79.4 | 57.0 | -28% |
| `matrix` | 476.2 | 25.7 | -95% |
| `nbody` | 213.4 | 93.5 | -56% |
| `map` | 159.2 | 122.9 | -23% |
| `trees` | 184.3 | 56.7 | -69% |
| `fannkuch` | 434.8 | 127.8 | -71% |
| `spectral` | 164.2 | 38.9 | -76% |
| `mandelbrot` | 62.3 | 45.8 | -26% |
| `queens` | 51.5 | 34.5 | -33% |
| `quicksort` | 105.4 | 63.6 | -40% |
| `levenshtein` | 219.9 | 57.3 | -74% |
| `crc` | 118.8 | 63.0 | -47% |
| `shapes` | 36.9 | 17.4 | -53% |
| `graph` | 83.5 | 60.7 | -27% |
| `words` | 50.3 | 44.7 | -11% |
| `closures` | 88.3 | 21.7 | -75% |

A server answers more requests:

| Request | 0.8.1 | 0.9.0 | Requests per second |
| --- | ---: | ---: | ---: |
| Short text | 121,183 | 163,757 | +35% |
| List as JSON | 132,342 | 143,844 | +9% |
| Part of the path | 167,358 | 181,780 | +9% |
| JSON in and out | 147,972 | 166,797 | +13% |

A native program grew from 0.99 to 1.23 MiB. Use `vela build --optimize size` if the size matters more.

You do not need to change your code. Compile the program again with 0.9, and the packages that it uses get the same improvements.

## Repeat the test {#repeat}

Install the compilers that you want to compare. A language without its compiler is left out.

```console
git clone --branch v0.14.0 https://github.com/stescobedo92/VelaMiniCompiler.git
cd VelaMiniCompiler
node benchmarks/languages/run.mjs --rounds 7 --memory yes
```

These results come from an Intel Core i9-12900K with Windows 11, on its fast cores and with the computer almost idle. The compilers were clang 22.1.3, rustc 1.99.1, Go 1.27.5 and the .NET SDK 10.0.405, all of them optimizing for speed. The [instructions](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.14.0/benchmarks/languages/README.md) explain the options and the HTTP test.
