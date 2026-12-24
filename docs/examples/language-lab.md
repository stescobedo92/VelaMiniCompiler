---
title: "Functions, types and failures"
description: "Run complete Vela programs and observe what happens at compile time, at runtime and during cleanup."
---

# Functions, types and failures

Use [the 0.12.0 examples](./#setup) from the repository root. Each tab is a separate file. Run one command at a time and compare the program output below the compiler messages.

## Read the return value {#control}

~~~sh
vela run examples/hello.vela
vela run examples/void-functions.vela
vela run examples/control-flow.vela
vela run examples/factorial.vela
~~~

::: code-group

<<< @/../examples/hello.vela [hello.vela]

<<< @/../examples/void-functions.vela [void-functions.vela]

<<< @/../examples/control-flow.vela [control-flow.vela]

<<< @/../examples/factorial.vela [factorial.vela]

:::

The greetings both print `Hello, Vela!`. The loop prints `loop completed with expected total` followed by `25`. The recursive program computes `10!` and prints `3628800`. Change the argument to `0` to exercise the base case.

## Pass data to functions {#arguments}

~~~sh
vela run examples/named-default-arguments.vela
vela run examples/lambda-capture.vela
vela run examples/generics.vela
vela run examples/destructuring.vela
~~~

::: code-group

<<< @/../examples/named-default-arguments.vela [named-default-arguments.vela]

<<< @/../examples/lambda-capture.vela [lambda-capture.vela]

<<< @/../examples/generics.vela [generics.vela]

<<< @/../examples/destructuring.vela [destructuring.vela]

:::

- Compare `14`, `19` and `22` to see which arguments receive defaults. The closure prints `Hello Vela` and the generic function prints `7`.
- Destructuring yields `api`, `8`, `localhost` and `8080` on separate lines. Swap the input values and watch which bindings change.

## Choose a representation {#types}

~~~sh
vela run examples/primary-constructors.vela
vela run examples/types-objects.vela
vela run examples/multiple-interfaces.vela
vela test examples/integration/record-methods.vela
~~~

::: code-group

<<< @/../examples/primary-constructors.vela [primary-constructors.vela]

<<< @/../examples/types-objects.vela [types-objects.vela]

<<< @/../examples/multiple-interfaces.vela [multiple-interfaces.vela]

<<< @/../examples/integration/record-methods.vela [record-methods.vela]

:::

The first program prints `Ada` and `125`. The counter starts its output with `4` and `Counter`. Calling through two interfaces produces `requests`, `42` and `0`. The record test checks that three units of cost times four items yield `12`.

Try changing `item.total()` to `item.price()` in a copy. The compiler reports `VEL3043` because `price` is private. See [visibility across files](../overview/support#modules) for a package example.

## Distinguish a missing value from an error {#results}

~~~sh
vela run examples/match-option-result.vela
vela run examples/contracts.vela
vela run examples/language-foundations.vela
vela run examples/managed-resources.vela
~~~

::: code-group

<<< @/../examples/match-option-result.vela [match-option-result.vela]

<<< @/../examples/contracts.vela [contracts.vela]

<<< @/../examples/language-foundations.vela [language-foundations.vela]

<<< @/../examples/managed-resources.vela [managed-resources.vela]

:::

`Option` models absence and `Result` preserves a reason for failure. The first program visits all four branches, printing `21`, `missing`, `42` and `error: not available`. Division prints `7`. In a copy, change `divide(42, 6)` to `divide(42, 0)` to see the assertion fire before the division.

The async example prints `42`, `finally` and then `deferred cleanup`. Compare the managed list with [explicit stream ownership](./native-targets#ownership) and the [channel pipeline](./concurrent-pipeline).

## Inspect a diagnostic {#diagnostics}

~~~sh
vela run examples/attributes.vela
vela doc examples/attributes.vela --output attributes.md
vela check examples/diagnostics.vela
~~~

::: code-group

<<< @/../examples/attributes.vela [attributes.vela]

<<< @/../examples/diagnostics.vela [diagnostics.vela]

:::

The first program prints `running build` and `0.2.0`. Inspect the documentation for the visible declarations. The last command **should fail** with `VEL3004` at the assignment to `answer`. Use `var` if it must change and print the value to address `VELW005`. [Diagnostic reference](../language/diagnostics).
