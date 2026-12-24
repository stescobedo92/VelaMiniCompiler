---
title: Performance
description: Vela compared with C++, Rust, Go and C# in nineteen programs and an HTTP server, with the code and the command to repeat it.
---

# Performance

In these tests Vela 0.9 is as fast as Go and C#, close to C++ and slower than Rust. It checks every whole number, index and real result while it runs, and it uses more memory than C++, Rust and Go. This page has all the results, also those in which Vela loses.

| Time of Vela compared with | The 19 tests | Without `map` and `trees` |
| --- | ---: | ---: |
| C++ | 3% less | 13% more |
| Rust | 13% more | 25% more |
| Go | the same | the same |
| C# | 3% less | 3% less |

Each number is the geometric mean, so every test counts the same. `map` and `trees` measure the hash map of the standard library and the allocator more than the compiler, and C++ and Rust can use faster ones. That is why the second column leaves them out.

## Nineteen programs {#programs}

Milliseconds, so less is better. The fastest one is in bold.

| Test | Vela | C++ | Rust | Go | C# |
| --- | ---: | ---: | ---: | ---: | ---: |
| `fib` | **218.2** | 219.6 | 221.2 | 306.1 | 228.1 |
| `sieve` | 56.5 | 58.6 | 55.9 | **53.7** | 59.7 |
| `matrix` | 25.8 | **18.9** | 19.0 | 39.6 | 65.9 |
| `nbody` | 94.5 | 72.9 | **61.0** | 104.9 | 68.2 |
| `map` | **115.9** | 469.4 | 150.6 | 153.4 | 116.8 |
| `trees` | **56.5** | 207.2 | 202.4 | 57.0 | 57.8 |
| `fannkuch` | **130.3** | 130.6 | 133.6 | 138.6 | 134.3 |
| `spectral` | 40.2 | **31.1** | 31.5 | 31.5 | 31.7 |
| `mandelbrot` | 46.3 | 41.6 | **40.0** | 41.4 | 44.5 |
| `queens` | 34.8 | 36.0 | 33.1 | **31.1** | 34.2 |
| `quicksort` | 65.8 | 59.0 | 63.1 | **57.6** | 62.0 |
| `levenshtein` | 57.0 | 28.7 | **26.8** | 48.8 | 47.7 |
| `crc` | 63.9 | 60.5 | 62.6 | **55.5** | 62.8 |
| `shapes` | 17.6 | 21.5 | 23.2 | 51.1 | **16.0** |
| `graph` | 54.4 | 47.6 | 37.2 | **29.0** | 52.7 |
| `words` | 39.5 | **33.6** | 53.9 | 42.7 | 38.8 |
| `closures` | 21.7 | **15.6** | **15.6** | 19.0 | 30.7 |
| `sort` | 44.7 | 36.9 | **14.1** | 45.5 | 60.8 |
| `text` | 35.5 | 45.8 | 21.0 | **20.5** | 29.2 |

Each program has the same algorithm in the five languages, without `unsafe`, vector instructions written by hand or another allocator. The table has the least time of 35 runs, and the test fails if two languages give different results.

A difference below 10% says little. The place of a function inside the program changes a result, also when its code is the same: `fib` takes between 180 and 220 ms in Vela, and `shapes` took 20 or 51 ms in C++. That is why C++ aligns its functions with `-falign-functions=64`, which gives its good result.

### Where Vela is behind {#behind}

These are the tests in which another language is at least 15% faster.

| Test | Vela | The fastest | Times |
| --- | ---: | ---: | ---: |
| `sort` | 44.7 | 14.1 (Rust) | 3.2 |
| `levenshtein` | 57.0 | 26.8 (Rust) | 2.1 |
| `graph` | 54.4 | 29.0 (Go) | 1.9 |
| `text` | 35.5 | 20.5 (Go) | 1.7 |
| `nbody` | 94.5 | 61.0 (Rust) | 1.5 |
| `closures` | 21.7 | 15.6 (C++) | 1.4 |
| `matrix` | 25.8 | 18.9 (C++) | 1.4 |
| `spectral` | 40.2 | 31.1 (C++) | 1.3 |
| `words` | 39.5 | 33.6 (C++) | 1.2 |
| `mandelbrot` | 46.3 | 40.0 (Rust) | 1.2 |
| `crc` | 63.9 | 55.5 (Go) | 1.2 |

- `sort`: a list of C++, Rust or Go contains the records. A list of Vela contains references to them, so a comparison has to look for two records in memory. Declare a `struct` if you want the values in the list.
- `text`: Rust and Go read a part of a text without copying it. Vela creates a new text for each line and each field.
- `levenshtein`, `nbody` and `spectral`: C# is also faster than Vela here, and it does not check sums or real results. Part of the difference is the price of those checks.
- `graph`: C# takes the same time. Both use the .NET runtime.

### Memory {#memory}

Megabytes, the most that each program had. A Vela program starts at about 8 MB because it includes a garbage collector.

| Test | Vela | C++ | Rust | Go | C# |
| --- | ---: | ---: | ---: | ---: | ---: |
| `fib` | 8 | **4** | 5 | 6 | 8 |
| `sieve` | 69 | **24** | 24 | 48 | 69 |
| `matrix` | 40 | **10** | 10 | 18 | 40 |
| `nbody` | 8 | **4** | 5 | 6 | 8 |
| `map` | 398 | 102 | **62** | 78 | 358 |
| `trees` | 37 | **12** | 13 | 20 | 37 |
| `fannkuch` | 8 | **4** | 5 | 6 | 8 |
| `spectral` | 9 | **4** | 5 | 6 | 9 |
| `mandelbrot` | 8 | **4** | 5 | 6 | 8 |
| `queens` | 8 | **4** | 5 | 6 | 8 |
| `quicksort` | 13 | **8** | 8 | 20 | 12 |
| `levenshtein` | 9 | **4** | 5 | 7 | 9 |
| `crc` | 13 | **8** | 8 | 20 | 12 |
| `shapes` | 9 | **4** | 5 | 7 | 9 |
| `graph` | 74 | **18** | 22 | 43 | 73 |
| `words` | 30 | **4** | 5 | 13 | 30 |
| `closures` | 9 | **4** | 5 | 7 | 10 |
| `sort` | 90 | **13** | 13 | 24 | 34 |
| `text` | 87 | 25 | **14** | 54 | 99 |

The collector also waits before it returns memory. If a server has little memory, set a limit with [`DOTNET_GCHeapHardLimit`](https://learn.microsoft.com/en-us/dotnet/core/runtime-config/garbage-collector#heap-limit), whose value is hexadecimal: `10000000` is 256 MB. The program collects more often, and fails if it needs more.

### The code {#code}

| Test | What it does | Code |
| --- | --- | --- |
| `fib` | Calls a recursive function 331 million times | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/vela/src/main.vela#L13) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/cpp/main.cpp#L24) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/rust/main.rs#L12) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/go/main.go#L21) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/csharp/Program.cs#L8) |
| `sieve` | Finds the primes up to 20 million | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/vela/src/main.vela#L17) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/cpp/main.cpp#L28) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/rust/main.rs#L15) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/go/main.go#L22) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/csharp/Program.cs#L10) |
| `matrix` | Multiplies two matrices of 512 × 512 | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/vela/src/main.vela#L34) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/cpp/main.cpp#L43) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/rust/main.rs#L31) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/go/main.go#L37) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/csharp/Program.cs#L25) |
| `nbody` | Moves five objects that attract each other | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/vela/src/main.vela#L68) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/cpp/main.cpp#L69) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/rust/main.rs#L60) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/go/main.go#L63) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/csharp/Program.cs#L54) |
| `map` | Writes and reads numbers in a hash map | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/vela/src/main.vela#L101) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/cpp/main.cpp#L99) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/rust/main.rs#L102) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/go/main.go#L95) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/csharp/Program.cs#L86) |
| `trees` | Creates and visits many small objects | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/vela/src/main.vela#L136) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/cpp/main.cpp#L132) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/rust/main.rs#L137) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/go/main.go#L127) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/csharp/Program.cs#L113) |
| `fannkuch` | Reverses the permutations of 10 numbers | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/vela/src/main.vela#L144) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/cpp/main.cpp#L140) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/rust/main.rs#L144) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/go/main.go#L135) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/csharp/Program.cs#L121) |
| `spectral` | Computes a norm with many divisions | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/vela/src/main.vela#L231) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/cpp/main.cpp#L219) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/rust/main.rs#L220) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/go/main.go#L215) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/csharp/Program.cs#L199) |
| `mandelbrot` | Repeats a short loop of real numbers | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/vela/src/main.vela#L254) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/cpp/main.cpp#L236) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/rust/main.rs#L238) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/go/main.go#L237) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/csharp/Program.cs#L220) |
| `queens` | Places 12 queens on a chessboard | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/vela/src/main.vela#L297) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/cpp/main.cpp#L272) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/rust/main.rs#L278) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/go/main.go#L279) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/csharp/Program.cs#L259) |
| `quicksort` | Sorts an array with code of the program | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/vela/src/main.vela#L329) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/cpp/main.cpp#L303) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/rust/main.rs#L313) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/go/main.go#L310) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/csharp/Program.cs#L285) |
| `levenshtein` | Compares two sequences of 5000 numbers | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/vela/src/main.vela#L345) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/cpp/main.cpp#L319) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/rust/main.rs#L328) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/go/main.go#L326) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/csharp/Program.cs#L302) |
| `crc` | Computes CRC-32, one byte at a time | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/vela/src/main.vela#L383) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/cpp/main.cpp#L352) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/rust/main.rs#L360) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/go/main.go#L362) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/csharp/Program.cs#L335) |
| `shapes` | Calls methods of an interface | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/vela/src/main.vela#L439) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/cpp/main.cpp#L409) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/rust/main.rs#L410) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/go/main.go#L396) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/csharp/Program.cs#L354) |
| `graph` | Visits a graph made of lists | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/vela/src/main.vela#L462) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/cpp/main.cpp#L432) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/rust/main.rs#L433) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/go/main.go#L420) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/csharp/Program.cs#L374) |
| `words` | Counts texts in a hash map | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/vela/src/main.vela#L500) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/cpp/main.cpp#L462) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/rust/main.rs#L463) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/go/main.go#L452) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/csharp/Program.cs#L409) |
| `closures` | Calls a function that it receives | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/vela/src/main.vela#L526) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/cpp/main.cpp#L541) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/rust/main.rs#L486) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/go/main.go#L477) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/csharp/Program.cs#L472) |
| `sort` | Sorts 500,000 records by two fields | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/vela/src/main.vela#L544) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/cpp/main.cpp#L484) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/rust/main.rs#L512) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/go/main.go#L506) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/csharp/Program.cs#L429) |
| `text` | Creates and reads a text of 200,000 lines | [Vela](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/vela/src/main.vela#L564) · [C++](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/cpp/main.cpp#L510) · [Rust](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/rust/main.rs#L522) · [Go](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/go/main.go#L526) · [C#](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/csharp/Program.cs#L445) |

## An HTTP server {#http}

Requests per second, and below them the time in which 99% of the requests had an answer. The server had 2 processor cores (4 threads), and 64 connections asked at the same time.

| Request | Vela | Go | Rust | C# |
| --- | ---: | ---: | ---: | ---: |
| Short text | 171,285<br>1.50 ms | 161,162<br>1.80 ms | 133,744<br>3.65 ms | **177,713**<br>1.50 ms |
| List as JSON | **152,874**<br>1.50 ms | 105,124<br>3.09 ms | 111,076<br>4.22 ms | 143,263<br>1.06 ms |
| Part of the path | **184,568**<br>1.50 ms | 160,081<br>1.96 ms | 132,046<br>3.65 ms | 183,282<br>1.05 ms |
| JSON in and out | **168,447**<br>1.00 ms | 122,202<br>2.60 ms | 115,472<br>4.21 ms | 154,506<br>1.05 ms |

Go uses `net/http`, Rust uses axum and C# uses ASP.NET Core. Vela runs on the same server as C#, so a difference between those two is in the code around it. The test ran on Windows only, and Go and Rust are usually compared on Linux. Measure on your own system before you decide.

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
git clone --branch v0.9.0 https://github.com/stescobedo92/VelaMiniCompiler.git
cd VelaMiniCompiler
node benchmarks/languages/run.mjs --rounds 7 --memory yes
```

These results come from an Intel Core i9-12900K with Windows 11, on its fast cores and with the computer almost idle. The compilers were clang 22.1.3, rustc 1.99.1, Go 1.27.5 and the .NET SDK 10.0.405, all of them optimizing for speed. The [instructions](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.9.0/benchmarks/languages/README.md) explain the options and the HTTP test.
