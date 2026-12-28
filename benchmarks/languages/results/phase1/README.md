# Phase 1 results (measurement)

Taken on 2026-12-28 on an Intel Core i9-12900K with Windows 11, with the compiler of `97870f5`, which generates the same code
as 0.14.0 for these programs. Rivals: clang 22.1.3, rustc 1.101.0, Go 1.27.5 and the .NET SDK 10.0.405. The comparisons of
programs use the fast cores, 15 recorded rounds after one of warm-up, a shuffled order of the languages and 2,000 bootstrap
iterations. The results of 2026-12-26 are in the history of this folder.

```sh
node benchmarks/languages/run.mjs --rounds 15 --warmup 1 --memory yes --cores 5555 --seed 1 --json standard-1.json
node benchmarks/languages/run.mjs --rounds 15 --warmup 1 --memory yes --cores 5555 --seed 2 --json standard-2.json
node benchmarks/languages/run.mjs --rounds 15 --warmup 1 --memory yes --cores 5555 --profile tuned --json tuned-1.json
node benchmarks/languages/run.mjs --suite general --rounds 15 --warmup 1 --memory yes --cores 5555 --json general-standard-1.json
node benchmarks/languages/run.mjs --suite general --rounds 15 --warmup 1 --memory yes --cores 5555 --profile tuned --json general-tuned-1.json
node benchmarks/languages/dimensions.mjs --rounds 15 --json dimensions.json
node benchmarks/languages/http.mjs --seconds 10 --server-cores f --client-cores ffff00 --json http-1.json
```

The commands use the `vela` of the PATH. For another compiler, such as the one of `97870f5`, add
`--vela "dotnet <repo>/src/Vela.Cli/bin/Release/net10.0/vela.dll"`. The HTTP command ran three times, with bombardier 1.2.6.

The three files of the standard programs were recorded before `run.mjs` wrote the name of the suite.

## The goal and where it stands

The goal is that Vela takes, on average, the same time as C++, Rust and Go or less, for any kind of program. One program
can be somewhat behind. Geometric mean of the ratios of the medians, Vela / rival, so less than 1 is better:

| | C++ | Rust | Go | C# |
| --- | ---: | ---: | ---: | ---: |
| 19 standard programs, run 1 | 0.616 | 0.698 | 0.628 | 0.616 |
| 19 standard programs, run 2 | 0.619 | 0.699 | 0.628 | 0.611 |
| 19 standard programs, tuned | 0.603 | 0.715 | 0.600 | 0.579 |
| 14 general programs | **1.335** | **1.342** | **1.091** | **1.012** |
| 14 general programs, tuned | **1.463** | **1.281** | **1.033** | 0.960 |

The optimizer was written with the nineteen standard programs in view, and they say little about other ones. The general
programs were written afterwards. **The goal is met in the first group and not in the second.** We look for causes in the
general programs too, with profiles and prototypes. But each change is written and adjusted with another example of the same
problem, and the general programs only say whether it reached them.

## Repeatability

The two standard runs give the same verdict in 72 of 76 cells. The others are at the limit of the tie: `sieve` against C++, `queens` against C++, `fannkuch` against Rust, `nbody` against C#.

Noise of Vela against itself, the larger value of the two standard runs: 0.20 in `map`, 0.13 in `graph`, 0.09 in `closures`, 0.08 in `trees`, 0.07 in `matrix`, 0.07 in `sort` and up to 0.06 in the other standard
programs; 0.18 in `json`, 0.17 in `lu`, 0.14 in `bst`, 0.11 in `logs`, 0.10 in `kruskal`, 0.08 in `rpn`, 0.07 in `lz` and up to 0.04 in the other general ones,
where it is the larger value of the standard and the tuned run.

A change is kept when it improves its program by more than the noise, no other program takes over 3% more time, the
geometric mean is not over 1% worse and the memory is not over 5% more. If a noisy program is over a limit, it is measured
again with more rounds. Gains under 10% need a second build with another order of the code, because the place of a function
changes a result by up to 10%.

## Losses of the standard programs

The ratio is the larger of the two runs, and only for the rivals that are faster than the noise. The percentages come from
prototypes that change the generated C#, on the same computer.

| Program | Standard | Tuned | Cause |
| --- | --- | --- | --- |
| `sieve` | C++ 1.05, Rust 1.10, Go 1.13 | — | Each flag uses one bit, so marking it reads, changes and writes a word of 64 bits. With one byte for each flag, 10% less. Marking all the bits of a word at once when the step is less than 64, with one check for the whole loop, 36% less |
| `nbody` | Rust 1.06 | Rust 1.35 | Not known. With fewer copies of the objects to undo a group of iterations and a simpler counter, 4% less. With the tuned options, Rust takes 20% less time and Vela the same |
| `spectral` | — | C++ 1.09 | Not known |
| `queens` | Go 1.10 | Rust 1.07, Go 1.08 | Not known. It is not the checks: without all of them, the time is the same |
| `quicksort` | C++ 1.14, Go 1.15, C# 1.07 | C++ 1.12, Rust 1.07 | Not known. It is not the checks: without all of them, 3% less |
| `shapes` | C# 1.12 | — | Each `Double` result is checked twice, in the method and in the sum. Without the checks, 16% less |

## Losses of the general programs

The percentages come from prototypes too.

| Program | C++ | Rust | Go | C# | Cause |
| --- | ---: | ---: | ---: | ---: | --- |
| `knapsack` | 2.52 | 1.39 | 0.86 | 1.39 | A loop that keeps the greater of two numbers, one at a time. With vectors, 54% less |
| `collatz` | 2.39 | 2.39 | 1.43 | 1.48 | Part of it is the check of the product of two `Long`. With a cheaper one, 26% less |
| `dijkstra` | 1.36 | 2.25 | 1.28 | 1.02 | A jump that depends on the data, which rustc avoids. Without it, 30% less time |
| `hash32` | 2.20 | 2.24 | 1.91 | 1.76 | Operations of 32 bits done with `Long`, masks and checks. With numbers of 32 bits, 46% less |
| `bigint` | 1.64 | 1.74 | 1.92 | 1.69 | The check of the product of two `Long`. With a cheaper one, 37% less |
| `life` | 1.76 | 1.09 | 1.20 | 1.25 | Checks of sums that cannot overflow. Without them, 23% less |
| `json` | 1.71 | 1.65 | 1.16 | 1.13 | Not known. In a profile of Linux, 45% of the time is new memory that the system prepares |
| `vm` | 1.51 | 1.16 | 1.15 | 1.22 | Checks of numbers, such as `index + 1` before the check of the array. Without all of them, 25% less |
| `rpn` | 1.24 | 1.09 | 1.23 | 0.88 | Not known |
| `logs` | 0.75 | 0.87 | 1.24 | 0.63 | Not known |
| `lz` | 1.05 | 1.20 | 1.12 | 1.17 | Part of it is the check of the product of two `Long` |
| `lu` | 1.19 | 1.19 | 0.66 | 0.48 | Part of it is the check for infinity in the vector loop. With a cheaper one, 7% less |
| `bst` | 0.82 | 0.79 | 1.00 | 1.00 | No loss |
| `kruskal` | 0.45 | 0.94 | 0.32 | 0.36 | No loss |

With the tuned options, clang computes `life` with vectors and takes 4.0 ms against 55.6 ms of Vela.

## Memory

The most that each program had, in MB, with the standard options, for those at 30 or more. It is one sample, and it depends on
when the collector runs: `rpn` had 36 MB in this run and 65 in the tuned one, and `logs` had 66 and 58. So the limit of 5%
needs several samples. A Vela program starts at about 8 MB because it includes a garbage collector.

| Program | Vela | Least of the rivals |
| --- | ---: | ---: |
| `map` | 137 | 62 |
| `graph` | 91 | 18 |
| `logs` | 66 | 14 |
| `json` | 62 | 14 |
| `lz` | 56 | 16 |
| `text` | 53 | 14 |
| `kruskal` | 46 | 12 |
| `sort` | 41 | 12 |
| `matrix` | 40 | 10 |
| `trees` | 37 | 12 |
| `rpn` | 36 | 14 |
| `bst` | 33 | 10 |
| `words` | 30 | 4 |

`map` was at 395 MB in 0.13. The goal of removing half of the excess of 0.13 is still open for `graph`, `text`, `words` and
`sort`.

Two settings of the collector were tried and are not used. `System.GC.ConserveMemory` at 5 removes between a quarter and a half
of the memory of `map`, `graph`, `matrix`, `lz` and `rpn`, but `lz` takes 4% more time. A limit of 8 MB for new objects makes
`trees` take 78% more.

## Other measurements

| | |
| --- | ---: |
| Hello world: first build, build without changes, build after changing a line | 6.4 s, 0.23 s, 3.8 s |
| `vela check`, median | 160 ms |
| Size and start of the executable | 1.19 MB, 18.5 ms |
| Restore without dependencies, cold and warm | 140 ms, 139 ms |
| Editor with 50 files: hover and completion, p95 | 7.6 ms, 5.8 ms |
| Editor with 50 files: diagnostics after opening and after a change | 497 ms, 138 ms |

HTTP, median of three runs. Requests per second, and the time in which 99% of them had an answer:

| Request | Vela | Go | Rust | C# |
| --- | ---: | ---: | ---: | ---: |
| Short text | 173,876 · 1.50 ms | 155,314 · 2.04 ms | 129,136 · 3.66 ms | 181,133 · 1.53 ms |
| List as JSON | 151,609 · 1.87 ms | 101,718 · 3.15 ms | 109,705 · 4.63 ms | 143,006 · 1.50 ms |
| Part of the path | 176,556 · 1.50 ms | 156,384 · 2.05 ms | 128,266 · 3.68 ms | 184,966 · 1.52 ms |
| JSON in and out | 163,908 · 1.50 ms | 120,901 · 2.64 ms | 112,394 · 4.30 ms | 157,413 · 1.53 ms |

`benchmarks/Vela.Runtime.Benchmarks` repeats each workload until a sample is long enough for the clock and prints the median
of 15 samples. Two runs in a row differed by 10% in the median workload and by 23% at most, so a change in one of them needs
several runs. `-- --check` verifies the results.

## What was not measured

Linux and macOS, other processors, and builds that use a profile (`"pgo": false` in every file).
