---
title: Diagnostics
description: Compiler phases, colors, and runtime error locations.
---

# Diagnostics & safety

See the [module access example](/overview/support#modules) for the development compiler’s visibility diagnostics.

The CLI prints color-aware phases by default; use `--quiet` or `--color never`
when scripting.

Runtime faults (overflow, division by zero, null, index, missing map key, cast,
cancellation) become Vela exceptions with source locations when lowered through
the checked runtime helpers. Arithmetic failures point at the failing operator.

Compiler codes such as `VEL3002` (type mismatch) and `VEL3030` (a lambda with
more than 16 parameters or a `Void` parameter) point at the offending span.
`VEL3002` also reports an operator that a type parameter's constraint does not
allow (`+` needs `Numeric`; `<` needs `Comparable` or `Numeric`), and `VEL3010`
an unknown constraint (use `Comparable`, `Equatable`, `Numeric`, or an
interface).

The unused-binding lints `VELW005` and `VELW006` check local variables and
constants; parameters and loop, `catch`, and pattern bindings are exempt, and a
name that starts with `_` is never reported. Recent additions:

| Code | Meaning |
| --- | --- |
| `L010` | Malformed numeric literal (misplaced `_`, integer suffix on a real) |
| `L011` | Single `}` inside an interpolated string; write `}}` |
| `P017` | An `if` expression needs an `else` branch |
| `P018` | An enum variant field declares a default value |
| `P019` | More than 500 [nested levels](./grammar#rules); use a list or a loop |
| `VEL3000` | A name is declared twice, or a member uses a name that every type already has, such as `ToString`, or an `Equals` that would replace how its values are compared |
| `VEL3006` | The compiler cannot infer a type: write the type of the variable for `nil` and `[]`, or the type arguments of the call |
| `VEL3004` | A change to a constant, a `let` binding or a field that is not `var`, also inside a struct that such a field has |
| `VEL3023` | The arguments of a call do not match the parameters, or the default value of a parameter uses itself |
| `VEL3031` | Compound assignment used as a value, or a change that only the copy of a struct would receive |
| `VEL3032` | Range outside a `for` header, non-integer bound, or zero step |
| `VEL3033` | A `Void` value inside an interpolated string |
| `VEL3034` | Constant initializer is not a compile-time constant, or is cyclic |
| `VEL3035` | A `match`/`if` expression branch produces no value |
| `VEL3036` | An enum variant contains its own enum by value; store it in a `List` or a class |
| `VEL3037` | A type argument does not satisfy the constraint of a type parameter |
| `VEL3038` | A `@test` function declares parameters or generic parameters, does not return `Void`, or is `main` |
| `VEL3051` | A type, name or field that a [GraphQL schema](../guides/graphql#types) cannot represent |
| `VEL3052` | A type, name, number or error code that [gRPC](../guides/grpc#types) cannot represent |
| `VEL3053` | A statement computes a value that nobody uses, or an `async fn` calls another one without `await` |
| `VEL3054` | A [parallel loop](../guides/parallel#rules) changes something that its iterations share |
| `VEL3055` | A type, a default value, a constant text or a data contract needs too much code. The name of a type, such as `List<Int>`, can have 8,192 characters. The default values that are inside one another can have about 500 levels of syntax in total. The ones of the calls of an expression can have 134 million characters of generated code, counted once for each level of the expression that contains them. The other limits are for the whole program: about 4 million characters for its long types and its default values, 8 million for the constant texts that the compiler joins with `+`, about 8 million for the code that reads and writes types as JSON, YAML, GraphQL, Protobuf or rows of a database, and 262,144 fields in the types that the data contracts and the parallel loops use, where a field with a long type counts as several |
| `VELW004` | Warning: a constant `Int` expression always overflows or divides by zero |
| `VELW005` | Warning: a local variable or constant is never used; prefix it with `_` to keep it |
| `VELW006` | Warning: a `var` binding is never reassigned; declare it with `let` |
| `VELW007` | Warning: `vela test` found no `@test` functions |
| `VELW008` | Warning: a statement outside of a function never runs, because the program has a `main` function |
| `VEL9001` | The command was cancelled (Ctrl+C); exit code 130 |
| `VEL9002` | `vela fmt` left a file with syntax errors untouched |
| `VEL9003` | `vela fmt --check` found unformatted files; exit code 1 |
