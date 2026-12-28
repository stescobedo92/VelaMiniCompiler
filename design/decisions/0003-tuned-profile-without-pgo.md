# Decision 0003: The tuned profile ships without PGO for now

Date: 2026-12-26. Status: accepted for Phase 1.

## Context

Master prompt 6.3 defines the tuned table with `-O3 -march=x86-64-v3 -flto`
plus PGO for C++, equivalent Rust flags plus PGO, and `GOAMD64=v3` plus PGO
for Go. C# and Vela take the same instruction set through Native AOT /
`--cpu x86-64-v3`.

## Choice

`run.mjs --profile tuned` applies every compile flag above and records
`"pgo": false` in its JSON. Profile-guided optimization is deferred:

- Go PGO needs a `default.pgo` profile captured from the program itself
  (runtime pprof). The shared benchmark programs do not capture profiles, and
  adding capture code would change the program that every language runs,
  which the fairness rules forbid.
- Clang and rustc PGO need a generate/run/merge/rebuild cycle per test
  program, plus `llvm-profdata` plumbing that does not exist in the runner.

The Phase 1 programme goal (master prompt 6.6) is judged on the standard
table; the tuned table is published whatever it shows, labelled as
flags-only until PGO lands.

## Consequences

- Tuned numbers understate what a PGO build could do for C++, Rust and Go,
  by an amount that differs per toolchain. They must not be quoted as PGO results.
- When PGO is added, the JSON flag flips to `true` and tuned baselines must
  be retaken; standard-table history is unaffected.

## What would reverse it

A profile-capture design that leaves the shared programs untouched (for
example an external sampling profiler accepted by all three toolchains), or
the owner prioritising PGO over the Phase 3 and 4 work that follows Phase 1.
