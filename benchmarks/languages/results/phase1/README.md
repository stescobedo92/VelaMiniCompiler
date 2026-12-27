# Phase 1 baseline (measurement)

Taken 2026-12-26 on the owner's machine: Intel Core i9-12900K, Windows 11 Pro 10.0.26300,
Balanced power plan, 31.75 GB RAM. Product code `b91247e` (Vela 0.14.0) plus the Phase 1
benchmark-tooling commits on the same branch (`932d584` for the standard runs). Compilers:
Vela 0.14.0 on the repo SDK 10.0.405, clang 22.1.3, rustc 1.101.0, Go 1.27.5, C# on SDK 10.0.405.
Affinity `--cores 5555`, 15 recorded rounds after 1 warm-up round, language order shuffled per
round from `--seed 1`, bootstrap 2,000 iterations. Commands:

```sh
node benchmarks/languages/run.mjs --rounds 15 --warmup 1 --memory yes --cores 5555 \
  --vela "dotnet <repo>/src/Vela.Cli/bin/Release/net10.0/vela.dll" --json baseline-standard-N.json
node benchmarks/languages/run.mjs --rounds 7 --warmup 1 --cores 5555 --profile tuned \
  --vela "dotnet <repo>/src/Vela.Cli/bin/Release/net10.0/vela.dll" --json baseline-tuned-1.json
node benchmarks/languages/dimensions.mjs --rounds 5 \
  --vela "dotnet <repo>/src/Vela.Cli/bin/Release/net10.0/vela.dll" --json dimensions.json
```

Local runs used the isolated environment of design decision 0002 (repo SDK first on PATH;
temp and NuGet caches under `artifacts/`). The tuned profile is flags-only (`"pgo": false`,
decision 0003). HTTP (`http.mjs`) was not measured: `bombardier` is not installed on this
machine and installing it needs the owner's yes.

## Repeatability and the noise floor

Three standard runs were taken. Run 1 is kept as evidence but is not used for verdicts: rival
samples show sustained spikes (`sieve` in C++ between 62.9 and 221.4 ms), while Vela samples are
stable, so run 1 medians for rivals are inflated. Runs 2 and 3 agree on 71 of 76 verdict cells;
every disagreement is a boundary case listed in the analysis notes (sieve against C++ and C#,
matrix against Rust, trees against Go, queens against C#). The geometric-mean verdict is the
same in all three runs:

| Geometric mean of median ratios (Vela / rival) | Run 1 | Run 2 | Run 3 | Tuned |
| --- | ---: | ---: | ---: | ---: |
| C++ | 0.615 | 0.612 | 0.620 | 0.615 |
| Rust | 0.676 | 0.690 | 0.684 | 0.727 |
| Go | 0.619 | 0.616 | 0.623 | 0.602 |
| C# | 0.577 | 0.600 | 0.587 | 0.572 |

So the section 6.6 programme goal on the geometric mean (beat each language in the standard
table) already holds at 0.14.0. What remains is the per-program goal (nothing more than 5%
behind the best rival) and memory.

A/A noise for Vela (runs 2–3) splits the suite in two: most compute-bound programs sit between
0.012 (`quicksort`) and 0.05, with `matrix` and `closures` around 0.13–0.15, while the
allocation-bound programs spread from 0.12 (`text` in run 3) to 0.50 (`map` in run 3; `graph`,
`sort` and `trees` between 0.21 and 0.38). Verdict cells for the second group, and cells whose ratio sits inside the tie
band, are expected to flip between runs; later phases should gate those programs on median
ratios and allocated bytes, not on verdict labels alone.

## Losses to work on (standard profile, runs 2–3)

| Program | Best rival, ratio | Profile evidence | Cause to confirm in the owning phase |
| --- | --- | --- | --- |
| `quicksort` | Go/C++ ≈ 1.11, C# ≈ 1.06 | All time inside the recursive `quicksort` (4.45M calls over 5 profile runs), ~0 bytes allocated there | Bounds-checked `Array<Int>` accesses in the two partition scans (source-inferred). Phase 4: range proofs for `low`/`high` against `first..last`. |
| `queens` | Go ≈ 1.12 | `place` recursion 4.28M calls, negligible allocation | Three checked `Array<Bool>` accesses per candidate with computed indexes `row + c`, `row - c + n` (source-inferred). Phase 4. |
| `shapes` | C# ≈ 1.10 | ~100M `area` interface calls over 5 runs, ~0 bytes there | Interface dispatch plus checked `Double` arithmetic; C# is the same runtime, so the gap is code shape, not the platform. Phase 4: sealed/generated dispatch. |
| `nbody` | Rust ≈ 1.05 standard, 1.37 tuned | All time in `t_nbody`, ~0 bytes | Checked `Double` field arithmetic in the pair loop. Tuned Rust gains from vectorisation (63→48 ms) while Vela tuned does not move (65 ms), which is the single largest tuned-table warning. Phase 4. |
| `trees` | Go 1.06–1.27 (unstable) | 839 MB allocated over 5 runs in `make`, GC pause 331 ms | Binary-tree node allocation rate; the variance is GC, not instruction mix. Phase 4 allocation work. |
| `sort` | Rust ≈ 1.05–1.08 (tie band) | 29 MB over 5 runs; library sort, not the `quicksort` program | Key-packing passes for two keys at 500k records. Phase 3 measures the candidates. |
| `sieve` | Rust 1.05 in run 2, 0.82 in run 3 (tie, unstable samples) | `Array<Bool>` of 20M, 20 MB allocated per run | Variable-step inner loop with checked stores. Phase 4. |

Updated targets against master prompt 6.6: `graph`, `crc` and `closures` are wins, as reported
for 0.14; `map` is now also a clear win (medians 65.2 ms against 133.9 ms for C# in run 2 and
104.7 against 193.7 in run 3, ratios 0.487 and 0.541, after the `VelaIntMap` commits). Still open: `quicksort` (was "tie"), `queens`, `shapes`, `nbody`, `sort`
(was "win"), `trees`.

## Memory

Peak working set (run 2/3, MB). Section 6.6 asks to remove at least half of the excess over the
best rival for `map`, `graph`, `sort`, `text` and `words`, measured from the 0.13.0 numbers:

| Program | 0.13.0 Vela / best | Now Vela / best | Excess removed |
| --- | --- | --- | --- |
| `map` | 395 / 62 | 137 / 62 | 77% — met |
| `graph` | 71 / 18 | 91 / 18 | none — 200k inner `List<Int>` objects; profile shows 46 MB fragmented at the last heap |
| `sort` | 58 / 13 | 41 / 13 | 38% |
| `text` | 52 / 14 | 53 / 14 | none — builder output plus per-field texts (103 MB allocated over 5 runs) |
| `words` | 30 / 4 | 30 / 4 | none — one interpolated text per token (203 MB over 5 runs) sells the whole budget before the map sees it |

Every Vela program also carries an ≈8 MB floor (the runtime and GC) against 4 MB for C++, which
dominates the small programs and is not part of the 6.6 target list.

## Other dimensions (`dimensions.json`)

- Hello world: cold build 14.8 s (no output folder, warm caches), unchanged build 0.42 s (the
  stamp hits and the SDK is skipped), one-line edit 7.4 s, `vela check` median 293 ms,
  executable 1,187,328 bytes, start-to-exit median 47 ms for the native binary.
- Templates: console output 1,187,328 bytes; api output 1,863,778 bytes; gui output 29,061,989
  bytes (framework-dependent bundles — the `.exe` alone, 162,304 bytes, is not the size).
- Restore of the dependency-free fixture: 288 ms cold cache, 263 ms warm. This measures
  overhead only; the 50-package gates are Phase 5.
- Editor on the generated 50-file project: hover p95 11.3 ms, completion p95 10.7 ms (medians
  under 1 ms; the p95 is the first, cold request of five), diagnostics 724 ms after open and
  177 ms after a change. Section 9.4 targets (p95 < 100 ms completion/hover, < 500 ms
  diagnostics) hold here, with open-time diagnostics the number to watch in Phase 6.

## Runtime suites

`benchmarks/Vela.Runtime.Benchmarks -- check` verifies sortedness, stability, serial/parallel
equality, map counts and text counts. Inputs are generated before timing, but each workload is
still a single sample after one warm-up call, so Phase 3 must add repetitions before using it for
keep/reject calls. Two numbers from the post-review run already frame Phase 3: comparator sort of
100k `Int` takes ~51 ms against ~1 ms for the digit path, and the views line split allocates
262,168 bytes for the positions of 20k lines against 1,598,456 bytes for materialised texts.
