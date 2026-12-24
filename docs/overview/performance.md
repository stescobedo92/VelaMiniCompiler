---
title: Performance
description: Vela compared with C++, Rust, Go and C# in nineteen programs and an HTTP server, with the code and the command to repeat it.
---

# Performance

In these tests Vela 0.11.0 is faster than Go and C#, and close to C++ and Rust. It checks every whole number, index and real result while it runs, and it uses more memory than C++, Rust and Go. This page has all the results, also those in which Vela loses.

These tests use one core and normal loops. Vela can also [divide a loop between several cores](../guides/parallel#speed) and [compute four numbers at a time](../guides/simd#speed). The other languages can do it too, so those times are not in this comparison.

| Time of Vela compared with | The 19 tests | Without `map` and `trees` |
| --- | ---: | ---: |
| C++ | 15% less | 3% less |
| Rust | 1% less | 8% more |
| Go | 13% less | 14% less |
| C# | 15% less | 17% less |

Each number is the geometric mean, so every test counts the same. `map` and `trees` measure the hash map of the standard library and the allocator more than the compiler, and C++ and Rust can use faster ones. That is why the second column leaves them out.

## Nineteen programs {#programs}

Milliseconds, so less is better. The fastest one is in bold.

| Test | Vela | C++ | Rust | Go | C# |
| --- | ---: | ---: | ---: | ---: | ---: |
| `fib` | **193.1** | 221.3 | 216.2 | 314.9 | 235.9 |
| `sieve` | 59.2 | 60.9 | 59.2 | **56.5** | 62.5 |
| `matrix` | 26.4 | **19.6** | 20.4 | 41.7 | 66.9 |
| `nbody` | 96.9 | 75.1 | **62.8** | 106.3 | 69.8 |
| `map` | 137.1 | 524.3 | 174.0 | 183.2 | **130.5** |
| `trees` | 60.7 | 217.0 | 216.9 | **56.3** | 60.8 |
| `fannkuch` | **132.7** | 132.9 | 137.5 | 142.2 | 136.7 |
| `spectral` | 40.3 | 32.1 | 32.2 | 31.7 | **31.6** |
| `mandelbrot` | 47.5 | 41.7 | **41.4** | 41.9 | 44.9 |
| `queens` | 35.9 | 37.2 | 33.2 | **32.4** | 34.5 |
| `quicksort` | 66.3 | 59.5 | 63.2 | **58.9** | 62.6 |
| `levenshtein` | 35.2 | 29.8 | **27.7** | 50.3 | 49.2 |
| `crc` | 65.7 | 61.7 | 65.6 | **58.1** | 65.2 |
| `shapes` | 18.3 | 21.7 | 23.5 | 52.3 | **16.7** |
| `graph` | 66.1 | 51.5 | 40.9 | **33.6** | 62.5 |
| `words` | 36.0 | **35.0** | 55.3 | 43.6 | 41.6 |
| `closures` | 22.6 | 15.9 | **15.6** | 19.5 | 31.0 |
| `sort` | 15.0 | 37.2 | **14.3** | 46.9 | 64.5 |
| `text` | **16.6** | 48.5 | 21.5 | 21.2 | 31.5 |

Each program has the same algorithm in the five languages, without `unsafe`, vector instructions written by hand or another allocator. The table has the least time of 70 runs, and the test fails if two languages give different results.

A difference below 10% says little. The place of a function inside the program changes a result, also when its code is the same: `fib` takes between 180 and 220 ms in Vela, and `shapes` took 20 or 51 ms in C++. That is why C++ aligns its functions with `-falign-functions=64`, which gives its good result.

### Where Vela is behind {#behind}

These are the tests in which another language is at least 15% faster.

| Test | Vela | The fastest | Times |
| --- | ---: | ---: | ---: |
| `graph` | 66.1 | 33.6 (Go) | 2.0 |
| `nbody` | 96.9 | 62.8 (Rust) | 1.5 |
| `closures` | 22.6 | 15.6 (Rust) | 1.4 |
| `matrix` | 26.4 | 19.6 (C++) | 1.3 |
| `spectral` | 40.3 | 31.6 (C#) | 1.3 |
| `levenshtein` | 35.2 | 27.7 (Rust) | 1.3 |

- `nbody` and `spectral`: C# is also faster than Vela here, and it does not check real results. Part of the difference is the price of those checks.
- `levenshtein`: Vela is faster than Go and C#. C++ and Rust do not check the sums.
- `graph`: C# takes the same time. Both use the .NET runtime.

### Memory {#memory}

Megabytes, the most that each program had. A Vela program starts at about 8 MB because it includes a garbage collector.

| Test | Vela | C++ | Rust | Go | C# |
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

The collector decides when it works, so `map`, `sieve` and `matrix` can use a third more or less in another run. It also waits before it returns memory. If a server has little memory, set a limit with [`DOTNET_GCHeapHardLimit`](https://learn.microsoft.com/en-us/dotnet/core/runtime-config/garbage-collector#heap-limit), whose value is hexadecimal: `10000000` is 256 MB. The program collects more often, and fails if it needs more.

### The code {#code}

| Test | What it does | Code |
| --- | --- | --- |
| `fib` | Calls a recursive function 331 million times | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L13) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L24) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L12) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L21) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L8) |
| `sieve` | Finds the primes up to 20 million | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L17) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L28) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L15) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L22) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L10) |
| `matrix` | Multiplies two matrices of 512 × 512 | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L34) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L43) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L31) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L37) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L25) |
| `nbody` | Moves five objects that attract each other | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L68) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L69) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L60) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L63) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L54) |
| `map` | Writes and reads numbers in a hash map | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L101) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L99) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L102) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L95) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L86) |
| `trees` | Creates and visits many small objects | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L136) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L132) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L137) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L127) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L113) |
| `fannkuch` | Reverses the permutations of 10 numbers | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L144) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L140) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L144) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L135) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L121) |
| `spectral` | Computes a norm with many divisions | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L231) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L219) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L220) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L215) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L199) |
| `mandelbrot` | Repeats a short loop of real numbers | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L254) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L236) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L238) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L237) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L220) |
| `queens` | Places 12 queens on a chessboard | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L297) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L272) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L278) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L279) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L259) |
| `quicksort` | Sorts an array with code of the program | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L329) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L303) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L313) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L310) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L285) |
| `levenshtein` | Compares two sequences of 5000 numbers | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L345) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L319) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L328) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L326) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L302) |
| `crc` | Computes CRC-32, one byte at a time | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L383) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L352) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L360) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L362) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L335) |
| `shapes` | Calls methods of an interface | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L439) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L409) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L410) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L396) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L354) |
| `graph` | Visits a graph made of lists | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L462) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L432) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L433) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L420) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L374) |
| `words` | Counts texts in a hash map | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L500) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L462) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L463) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L452) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L409) |
| `closures` | Calls a function that it receives | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L526) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L541) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L486) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L477) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L472) |
| `sort` | Sorts 500,000 records by two fields | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L544) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L484) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L512) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L506) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L429) |
| `text` | Creates and reads a text of 200,000 lines | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/vela/src/main.vela#L564) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/cpp/main.cpp#L510) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/rust/main.rs#L522) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/go/main.go#L526) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/csharp/Program.cs#L445) |

## An HTTP server {#http}

Requests per second, and below them the time in which 99% of the requests had an answer. The server had 2 processor cores (4 threads), and 64 connections asked at the same time.

| Request | Vela | Go | Rust | C# |
| --- | ---: | ---: | ---: | ---: |
| Short text | 171,285<br>1.50 ms | 161,162<br>1.80 ms | 133,744<br>3.65 ms | **177,713**<br>1.50 ms |
| List as JSON | **152,874**<br>1.50 ms | 105,124<br>3.09 ms | 111,076<br>4.22 ms | 143,263<br>1.06 ms |
| Part of the path | **184,568**<br>1.50 ms | 160,081<br>1.96 ms | 132,046<br>3.65 ms | 183,282<br>1.05 ms |
| JSON in and out | **168,447**<br>1.00 ms | 122,202<br>2.60 ms | 115,472<br>4.21 ms | 154,506<br>1.05 ms |

Go uses `net/http`, Rust uses axum and C# uses ASP.NET Core. Vela runs on the same server as C#, so a difference between those two is in the code around it. The test ran on Windows only, and Go and Rust are usually compared on Linux. Measure on your own system before you decide.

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
git clone --branch v0.11.0 https://github.com/stescobedo92/VelaMiniCompiler.git
cd VelaMiniCompiler
node benchmarks/languages/run.mjs --rounds 7 --memory yes
```

These results come from an Intel Core i9-12900K with Windows 11, on its fast cores and with the computer almost idle. The compilers were clang 22.1.3, rustc 1.99.1, Go 1.27.5 and the .NET SDK 10.0.405, all of them optimizing for speed. The [instructions](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.11.0/benchmarks/languages/README.md) explain the options and the HTTP test.
