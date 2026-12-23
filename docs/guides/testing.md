---
title: Testing and coverage
description: "@test functions, filters, statement coverage, property-based tests, and watch mode."
---

# Testing and coverage

[Test a workspace and measure coverage](../examples/project-tools#checks).

Mark top-level functions with `@test` and run them with `vela test`. A test
takes no parameters, returns `Void` (it may be `async fn`), and fails when an
`assert` fails or a runtime error escapes.

```vela
fn add(a: Int, b: Int) -> Int {
    return a + b;
}

@test
fn adds_small_numbers() -> Void {
    assert add(2, 2) == 4, "2 + 2 must be 4";
}
```

```powershell
vela test .
vela test . --filter adds
vela test . --coverage
vela watch . --test
```

## Coverage

`--coverage` builds an instrumented test program in its own cached workspace,
prints the statement coverage and uncovered lines of each file, with its path in
the project, and writes
`coverage.json` under `coverage/` (or `--output`). The exit code is still the
test run's exit code, so CI can gate on tests first and report coverage from
the same invocation.

## Property-based tests

`vela.std.test` provides deterministic property checks with seeded replay and
shrinking. A failing seed prints everything needed to reproduce the case:

```powershell
vela test . --filter forall
```

Use properties for invariants that examples cannot enumerate (parsers,
encoders, collections), and keep a few concrete `@test` cases for the edges
you already know about.

## Failure output

```text
running 2 tests
test suma_funciona ... ok (0.23 ms)
test suma_negativos ... FAILED (0.06 ms)

failures:
  suma_negativos (suma.vela:15:4)
    assertion failed: suma(-2, -3) == -4 (at suma.vela:16:5)

test result: FAILED. 1 passed; 1 failed; 0 filtered out; finished in 0.97 ms
```

Only the application's own tests run, not those of its source-library
dependencies. `VEL3038` rejects malformed tests and `VELW007` warns when a
program has none. See the [CLI reference](/reference/cli#tests) for the full
contract.

## Standalone test programs

Outside a package, name a file `*_test.vela` and point `vela test` at its
directory. Every discovered file compiles as an ordinary program and passes
by exiting with code 0, so top-level statements and plain `assert`s are all
you need:

```powershell
vela test .\checks
```

Directory discovery applies only when the directory has no `vela.toml`; a
package directory keeps the `@test` behavior above.
