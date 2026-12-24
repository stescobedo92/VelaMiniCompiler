# Vela and other languages

The same programs written in Vela, C++, Rust, Go and C#. The results of the last version are in
[Performance](https://stescobedo92.github.io/VelaMiniCompiler/overview/performance).

## Nineteen tests of one processor core

```console
node benchmarks/languages/run.mjs --memory yes
```

It builds the five programs, runs each test in a process of its own, prints the least time of each one and fails if two
languages give different results. A language whose compiler is not installed is left out.

| Option | |
| --- | --- |
| `--rounds 7` | How many times each test runs in each language. Inside each one, the test runs five times |
| `--only vela,rust` | The languages: `vela`, `cpp`, `rust`, `go`, `csharp` |
| `--tests sort,text` | The tests |
| `--memory yes` | Also the most memory that each program had |
| `--cores 5555` | A mask of the processor cores. Use it in a computer that has fast and slow cores |
| `--vela "dotnet vela.dll"` | The Vela compiler, when it is not the one that is installed |
| `--json results.json` | Writes the results |

| Test | What it does |
| --- | --- |
| `fib` | Calls a recursive function 331 million times |
| `sieve` | Finds the prime numbers up to 20 million in an array of `Bool` |
| `matrix` | Multiplies two matrices of 512 × 512 `Double` |
| `nbody` | Moves five objects that attract each other, 2 million steps |
| `map` | Writes and reads whole numbers in a hash map |
| `trees` | Creates and visits binary trees, which are many small objects |
| `fannkuch` | Reverses the start of every permutation of 10 numbers |
| `spectral` | Computes a norm with many real divisions |
| `mandelbrot` | Repeats a short loop of real numbers |
| `queens` | Counts the ways to place 12 queens on a chessboard |
| `quicksort` | Sorts an array with a sort written in the language |
| `levenshtein` | Compares two sequences of 5000 numbers |
| `crc` | Computes CRC-32, one byte at a time |
| `shapes` | Calls methods of an interface |
| `graph` | Visits a graph made of lists |
| `words` | Creates texts and counts them in a hash map |
| `closures` | Calls a function that it receives |
| `sort` | Sorts 500 000 records with the sort of the library and a function that compares two fields |
| `text` | Creates a text of 200 000 lines, divides it and reads its numbers |

## An HTTP server

```console
node benchmarks/languages/http.mjs --bombardier path/to/bombardier --server-cores f --client-cores ffff00
```

It starts a server in Vela, Go (`net/http`), Rust (`axum`) and C# (ASP.NET Core) and asks each one for the same four paths
with [bombardier](https://github.com/codesenberg/bombardier). Give the server few cores and the load generator many other ones.
If the server is not the slower of the two, the test measures the generator.

## Rules

- Each program is what a person would write in that language, with its standard library. There is no `unsafe`, no vector
  instructions by hand and no other allocator.
- The compilers optimize for speed: `clang++ -O2 -falign-functions=64`, `rustc -O`, `go build`, Native AOT for C# and `vela build` for Vela.
- C++, Go and C# do not detect a whole number that is too large, and neither does Rust with `-O`. Vela always does.
- C++ aligns its functions because the place of a function in the program changes a result: `shapes` took 20 ms or 51 ms
  with the same code. The same option makes Rust slower, so Rust does not have it. Go, C# and Vela have no such option.
- A test stays when Vela is behind in it.
