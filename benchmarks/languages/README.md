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
| `--suite general` | The [other fourteen programs](#fourteen-programs-of-other-kinds) instead of these nineteen |
| `--rounds 7` | How many times each test runs in each language. Inside each one, the test runs five times |
| `--warmup 1` | Extra rounds that run everything without recording samples |
| `--profile tuned` | The tuned compiler flags of section 6.3 (no PGO yet); the default is `standard` |
| `--seed 1` | Seed for the per-round shuffled language order and the bootstrap streams |
| `--bootstrap 2000` | Resamples behind each median-ratio interval |
| `--only vela,rust` | The languages: `vela`, `cpp`, `rust`, `go`, `csharp` |
| `--tests sort,text` | The tests |
| `--memory yes` | Also the most memory that each program had |
| `--cores 5555` | A mask of the processor cores. Use it in a computer that has fast and slow cores |
| `--vela "dotnet vela.dll"` | The Vela compiler, when it is not the one that is installed |
| `--json results.json` | Writes the results |
| `--baseline path/to/main` | Also run a previously built Vela benchmark executable in the same shuffled order |
| `--vela-executable path/to/main` | Use a prebuilt candidate and skip the Vela build. Also works with `http.mjs` for a prebuilt server |
| `--regression 10` | With `--baseline`, fail if any median time increases by more than 10% or cannot be compared |

### Compare two Vela builds

Build the same benchmark sources with the previous compiler first. Save that executable outside the benchmark
output directory, then run the new compiler on the same machine. On Windows use `before/main.exe`.

```console
vela build benchmarks/languages/vela --output before
node benchmarks/languages/run.mjs --only vela --vela path/to/new/vela --baseline before/main --rounds 7 --memory yes --json results.json
```

Each recorded round shuffles the language order from `--seed`, so no language always runs first or last.
The first table and `languages[].times` contain the minima in milliseconds. The comparison and `summary` use
the median, minimum, median absolute deviation and nearest-rank p95 of the recorded `samples`, one best-of-five time per process. `comparisons` holds the bootstrap 95% interval of each Vela/rival median ratio with its section 6.5 verdict, and `aa` the A/A noise of each program (needs eight samples). Ratios need at least four samples a side. With seven rounds
the p95 is the slowest of those seven values. `timeSavedPercent` gives every test equal weight:
`100 × (1 − geometric mean of new median / old median)`. A negative result means a slowdown. The overall figure
is unavailable if results disagree or a median is zero. `memory` records the peak in bytes from one additional run.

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

## Fourteen programs of other kinds

```console
node benchmarks/languages/run.mjs --suite general --memory yes
```

The optimizer of Vela was written with the nineteen tests in view, so their times say little about any other program. These
fourteen, in `general/`, are for checking that an improvement is not made for one test. You can look for causes in them, but
write and adjust each improvement with another example of the same problem, and run these at the end.

| Test | What it does |
| --- | --- |
| `json` | Creates a JSON text of 80 000 objects and reads it with a parser written in the language |
| `dijkstra` | Finds the cheapest paths of a grid of 500 × 500 with a heap written in the language |
| `life` | Runs 200 steps of the game of life in a grid of 256 × 256 |
| `lz` | Compresses a million numbers by looking for repeated parts, and restores them |
| `vm` | Interprets a small program, one instruction at a time |
| `bigint` | Computes the factorial of 5000 with a list of `Long` |
| `hash32` | Mixes blocks with the additions and rotations of 32 bits of SHA-256 |
| `kruskal` | Finds the cheapest tree of a graph with 400 000 edges: a sort and a union of sets |
| `bst` | Adds 200 000 keys to a binary search tree |
| `knapsack` | Fills a knapsack of capacity 100 000 with 200 objects |
| `lu` | Factors a matrix of 450 × 450 with pivots |
| `logs` | Reads 100 000 lines, adds them up by user and sorts the users |
| `collatz` | Follows the Collatz sequence of 300 000 numbers |
| `rpn` | Evaluates an expression whose tokens are the cases of an enum |

`hash32` uses unsigned numbers of 32 bits, which lose the high bits, in the other languages. Vela has no additions like
that, so its program uses `Long` and a mask.

## An HTTP server

```console
node benchmarks/languages/http.mjs --bombardier path/to/bombardier --server-cores f --client-cores ffff00
```

It starts a server in Vela, Go (`net/http`), Rust (`axum`) and C# (ASP.NET Core) and asks each one for the same four paths
with [bombardier](https://github.com/codesenberg/bombardier). Give the server few cores and the load generator many other ones.
Use `--json http.json` to keep the connection count, duration, CPU masks, successful request count, requests per
second and median, p95 and p99 latency in milliseconds. Each route warms up for two seconds. Use a version of
`bombardier` that reports all three percentiles, such as 1.2.6. Missing measurements and responses outside the
2xx range fail the run.
If the server is not the slower of the two, the test measures the generator.

## Rules

- Each program is what a person would write in that language, with its standard library. There is no `unsafe`, no vector
  instructions by hand and no other allocator.
- The compilers optimize for speed: `clang++ -O2 -falign-functions=64`, `rustc -O`, `go build`, Native AOT for C# and `vela build` for Vela.
- C++, Go and C# do not detect a whole number that is too large, and neither does Rust with `-O`. Vela always does.
- C++ aligns its functions because the place of a function in the program changes a result: `shapes` took 20 ms or 51 ms
  with the same code. The same option makes Rust slower, so Rust does not have it. Go, C# and Vela have no such option.
- A test stays when Vela is behind in it.
