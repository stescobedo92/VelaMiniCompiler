---
title: "Vela language contracts"
description: "Source grammar, typing rules, evaluation order, resource lifetimes and native compatibility in the development compiler."
---

# Vela language contracts

This working specification defines the rules below for code built from this checkout. “Must” expresses a conformance requirement. Each section names tests or runnable examples. Rules for target-specific behavior take precedence over general rules. The [tour](./tour) explains the language by example. [Compiler changes](../overview/next) identifies features added after 0.6.0.

## 1. Source text and names {#source}

Identifiers are case-sensitive. The first UTF-16 unit must be a letter or `_`. Subsequent units may also be digits. Literal digits are ASCII. Spaces, line breaks and comments separate tokens. A line comment starts with `//` or `#`. Block comments `/* ... */` may nest. Documentation comments `///` and `/** ... */` attach to the next declaration across whitespace. Source spans use a start offset and exclusive end.

Decimal, hexadecimal (`0x`) and binary (`0b`) integer literals allow `_` between digits. Fractional and exponent forms denote real numbers. Unsuffixed integers default to `Int`, real literals to `Double`. Suffixes `U`, `L`, `f`, `d` and `m` select `UInt`, `Long`, `Float`, `Double` and `Decimal`. Both `nil` and `null` denote an empty optional value in an admissible context.

Conformance suite — `Vela.Core.Tests`, lexer and parser cases.

## 2. Source grammar {#grammar}

The [grammar](./grammar) lists every token, production and precedence level, the contextual words, and how the parser continues after an error. A program must match it. The rules of the next sections restrict which declarations are valid in each place.

`try` requires a handler or a finalizer. `switch` cases use values, while `match` can bind the data of a variant.

Conformance suite — `GrammarConformanceTests` compares the published productions with the compiler. `ParserRecoveryTests` checks the messages and their places.

## 3. Types, binding and calls {#types}

- A `let` binding cannot be reassigned. A `var` binding permits assignments of a compatible type. An assignment with `=` is also an expression, whose value is the one that it stores, as in `n > 0 && (x = n) > 2`. A compound one, such as `+=`, is only a statement. The compiler must evaluate constants at compile time, including unused declarations. A binding must be visible at its use. A private member is accessible only in its declaring type. Internal declarations are package-local. An externally visible declaration must be public.
- `Int` and `UInt` are signed and unsigned 32-bit integers. `Long` is signed 64-bit. `Float` and `Double` use binary32 and binary64. `Decimal` uses the managed decimal type. `Text` denotes a string. `String` is an alias. `Void` is a return type. `Unit` is the legacy spelling. `T?` denotes `Option<T>`. Accessing an empty optional as a value fails.
- A record constructor follows field declaration order. A class has a constructor parameter list and initializes each field. A struct is constructed from fields. Assigning a struct copies it. A change through a variable, a field that is `var`, or an element of an `Array` or a `List` happens in that place, and a change that only a copy would receive is an error. Methods refer to the receiver as `self`. A concrete implementation must satisfy its declared interfaces. Tuples have two to eight elements. `record with { field: value }` evaluates the record, then each value in source order, and returns a copy with those fields changed. `with` is a keyword only when a brace, a name and a colon follow it. Variant payloads bind by position and `_` discards a value. A variant with a payload, used without arguments, is the function that constructs it. Enums must not recursively contain themselves by value.
- Required parameters precede optional ones. Positional arguments precede named arguments. Each argument is evaluated once. A default is evaluated at the call site and may use earlier parameters. Each type argument must satisfy its declared constraint, including `Numeric`, `Equatable`, `Comparable` or a user interface. Generic code may only use operations admitted by its constraints. Functions, types, methods and interface methods can declare type parameters.
- `[]` and `nil` have no type of their own. They take the type of the variable, field, parameter, element or result that receives them. Every expression with a function type can be called.

Conformance examples — `examples/generics.vela`, `examples/language-foundations.vela` and `ProjectTests`.

## 4. Evaluation and control flow {#evaluation}

Binary operators associate to the left. The lines below run from lowest to highest precedence. Unary operators bind more tightly. A short-circuit expression must skip its right operand when the left determines the result. A conditional expression must evaluate only the selected arm.

~~~text
||
&&
|
^
&
== !=
< <= > >=
<< >>
+ -
* / %
~~~

Arithmetic must detect integer overflow on checked operations, division by zero, invalid shifts and non-finite arithmetic results. The shift count must be nonnegative and less than the width of the left operand. Indexing must stay inside the collection. The managed backend raises runtime exceptions. Portable LLVM signals a failed check with a trap.

Range bounds and step are evaluated once. `..` excludes the end, `..=` includes it if reached. The default step is one. A zero step is invalid. A negative step descends. Stepping out of the signed domain terminates the range. `continue` advances the nearest loop and `break` exits it. A match must cover each possible variant or provide a default. Switch cases do not fall through.

Conformance examples — `examples/integration/portable-control.vela` and `eng/tests/portable-control.mjs`.

## 5. Exceptions, tasks and lifetimes {#resources}

An async call produces a `Future<T>`. Only an async function may await it. Cancellation is explicit. A `defer` captures the call target and arguments when registered. Each block must run registered actions in reverse order on normal exit, return, break, continue and exceptional exit. A catch handler must precede any broader handler that covers the same exception. A finalizer executes when leaving the protected construct.

Every failure that a program can handle derives from `VelaRuntimeException`, and exposes `message` and `source_location`. A failed `assert` raises `VelaAssertionException`. A SQL engine raises `VelaDatabaseException`, which also exposes `kind` and `code`. The kind is one of `unique`, `foreign_key`, `not_null`, `check`, `busy`, `unavailable`, `syntax` and `other`, and does not depend on the engine. An operation of a core module must not raise any other exception for an expected failure. The [failures of each module](../guides/failures#types) are part of this contract.

When no handler receives a failure, the program runs the registered actions and the finalizers, writes one line that starts with `error:` to standard error, and ends with the exit code 1. The line has the message and the source location. With `VELA_BACKTRACE=1` the stack trace of .NET follows. An exported function of a shared library that [has a status](../guides/native-interop#failures) returns it instead.

In functions using explicit stream transfers, a local owner originates from `memory`, `open_read`, `create` or `move` in a direct `let`. A moved or closed owner cannot be used. An owner scheduled for deferred close cannot move. A mutable loan excludes all other loans and use of its owner. Shared loans allow length inspection only. Loans end at lexical block exit and cannot be returned or captured. At joins, a possible move invalidates subsequent use. A loop cannot consume an outer owner. Violations produce `VEL3048`. See `CompilerContractTests`.

A loan may be passed positionally to a non-generic, synchronous Vela function with a `ByteStream` parameter. The call must supply all arguments. An exclusive loan may occupy only one position. The checker follows resolved targets and propagates read-only access across calls, including recursion. A callee cannot close, return, store or take ownership of its loan.

## 6. Packages, execution and binary compatibility {#abi}

Explicit module imports are resolved before function bodies. The default alias is the final segment. A program entry `main` takes no parameters or generic arguments. Use `Int` for an exit status or `Void` for success. Without a return type it returns `Void`. Statements outside of a function form a script and run only when there is no `main` (`VELW008`). Test mode invokes `@test` functions. A test function takes no parameters or type arguments, returns `Void` and may be async. Compiler errors prevent artifact generation.

An unqualified type or constant name denotes the declaration in its own module. If there is none, it denotes an accessible declaration in an imported module, and then one in a file without a module. Two accessible imports of the same name are an error (`VEL3050`). In `alias.Name`, the alias selects the module. Built-in type names keep their meaning except in a module that declares a type with that name. An enum pattern refers to the type of the matched value. Conformance examples — `TypeNamespaceTests` and `examples/packages/orders`.

The generated C header defines each exported signature. The shared-library calling convention is Cdecl. Text input is a borrowed UTF-8 pointer with a byte count. ABI v2 and v3 buffer results contain a pointer, length, capacity and allocator identifier. Length must not exceed capacity. The client must release a successful owned result through the same library exactly once. Use `vela_buffer_drop` to clear a descriptor. ABI v3 includes supported scalar arrays and options. A replacement must preserve package identity, library name, target, protocol, existing symbols, parameter order and result types. See [the executable compatibility check](../overview/next#ffi).

## 7. Numeric promotion and typed operations {#conversions}

An assignment or argument may widen `Int` or `UInt` to `Long`, `Float`, `Double` or `Decimal`. `Long` may widen to `Float`, `Double` or `Decimal`. `Float` may widen to `Double`. Conversion to floating point may round. `UInt` must be zero-extended. Signed integers must retain their sign.

Mixed arithmetic selects `Decimal` when the other operand is integral. Combining `Decimal` with `Float` or `Double` requires explicit conversion. Otherwise, precedence is `Double`, then `Float`, then `Long`. Arithmetic between `UInt` and a signed integer requires explicit conversion. A comparison produces `Bool` even when its inputs are promoted.

Each bound operation retains its source location, ordered operands and result type. `AndThen` and `OrElse` evaluate the second input only if the first does not determine the result. `Select` and `Match` evaluate only the chosen arm. A target unable to represent an instruction must reject the program. The `ir` text is diagnostic and may change between versions.

## 8. Explicit aggregate ownership {#ownership}

Operations from `vela.core.ownership` must directly initialize a `let` inside a function. `own` takes a fresh aggregate. Constructor arguments must be scalars or fresh values. An existing aggregate name, a reference hidden in a list and the result of an arbitrary function do not establish exclusive ownership.

| Operation | Precondition | Effect |
| --- | --- | --- |
| `borrow(x)` | Live owner without an exclusive loan | Allows scalar field and element reads. |
| `borrow_mut(x)` | Live owner without outstanding loans | Only this loan can read or write mutable fields or elements. |
| `move(x)` | Live local owner without loans at the same loop depth | Invalidates the previous name and creates a new owner. |

Analysis retains each loan until the last use in its region. A use inside a loop counts until loop exit. A possible move in any branch invalidates the owner at the join. Exception handlers and cleanup account for earlier moves. A loan cannot cross `await`, be captured by a closure, be stored, be returned or become an owner. Synchronous, non-generic Vela calls outside FFI may take loans with a complete positional argument list. Analysis propagates permissions to resolved targets, including recursion. An exclusive argument cannot occur twice. Violations produce `VEL3049`. The `ByteStream` rules in section 5 apply independently.

## 9. Interoperability contracts {#wire}

Clients must compile against the target header. On the verified 64-bit profiles, `vela_text` occupies 16 bytes. `vela_buffer` occupies 32 bytes with pointer, length, capacity and allocator ID at offsets 0, 8, 16 and 24. `vela_decimal` contains four 32-bit words ordered low, middle, high and flags. Status is a 32-bit integer. Success is 0. Codes 1 through 7 denote invalid argument, invalid UTF-8, wrong owner, wrong type, stale handle, cancellation and timeout. Internal error is 255.

In ABI v3 composite buffers, numbers are little-endian. An array starts with a signed 32-bit count. An option starts with byte 0 or 1, with a payload only for 1. A text element has a 32-bit byte count followed by UTF-8. A reader supports up to 1,000,000 elements and 16 MiB per text element. It must reject invalid lengths, truncation and trailing bytes. The signature determines the element type.

In the portable LLVM profile, records expand depth-first in declaration order. The external function takes one valid, aligned, distinct output pointer per result leaf. A callback that uses records receives their leaves in the same order, and writes each leaf of a record result through an output pointer. A leaf that it does not write is zero. The generated header converts them to and from C structures.

A client must keep callback context alive until release. Invocations of one binding may overlap or nest. Release fails while an invocation runs. Everything written before a binding is visible to its invocations, and everything that they write is visible after a successful release. Binding helpers return false for invalid operations and clear the binding before calling its optional destructor. Unwinding through C and retaining a copy of a live descriptor are forbidden.

## 10. Threads and memory {#memory}

Vela has no global variables, and every thread can read constants. Two tasks share memory only when both can reach the same captured variable, field, element or collection. A lambda captures the variable, not its value.

These operations order the work of two tasks. Everything that the first column did is visible to the second one.

| Before | After |
| --- | --- |
| Statements before `task_group_spawn` | The work |
| The work of a group | Statements after `await task_group_join_async`, also when it reports a failure of the work |
| Statements before a call to an async function | The function |
| An async function | Statements after its `await` |
| Statements before a value is sent to a channel | Statements after that value is received |
| Statements before `close` | Statements after a receiver learns that the channel is closed |
| Statements before `mutex_unlock` | Statements after the next `mutex_lock`, or a `mutex_try_lock` that returns true |
| Statements before `rwlock_write_unlock` | Statements after the next read or write lock |
| Statements before `rwlock_read_unlock` | Statements after the next write lock |
| Statements before `cancel` | Statements after `is_cancelled` returns true, or after an operation reports the cancellation |
| The creation of a singleton service | Every use of the service |
| Statements before a loop of `vela.core.parallel` | Every iteration |
| Every iteration | Statements after the loop, also when it reports a failure |

The statements of one task stay in order, also when it continues on another thread after an `await`. A join that ends because its own `Cancellation` was cancelled orders nothing, because the work can still be running.

Two accesses to the same place are a **data race** when at least one of them writes and none of these operations orders them. A program must not have data races. Without them, its result is that of some order of its statements. With one:

- A program that waits for a variable to change may wait forever.
- A read of a `Bool`, `Int`, `UInt`, `Float` or `Text`, or of a class, function or collection, returns a value that some task wrote. So does a read of a record from a variable or from a field of a class, and its fields are complete.
- A read of a `Long`, `Double`, `Decimal`, `Double4`, tuple, struct, optional value, `Result` or enum variant may mix two writes. So may a read of a record from a collection, a tuple, a struct, an optional value, or a variable or field whose type is a type parameter.
- A collection that one task changes while another uses it may lose elements or raise an exception. The same applies to a file, a connection or a form.
- A mixed value can cause an exception later. The program keeps all its checks, such as the one of an index, and never reads memory of other objects.

`Channel`, `Mutex`, `RwLock`, `TaskGroup` and `Cancellation` accept calls from several threads. The thread that takes a read or write lock must release it, so do not `await` while you hold one. Any task can release a mutex.

Functions of the portable profile have no shared variables. Several threads may call an exported function at the same time when each one passes different output pointers. Section 9 gives the rules for callbacks.

Conformance examples — `examples/integration/memory-model.vela` repeats these rules many times. CI runs it on Windows and Linux with x64 processors, and on Linux and macOS with ARM64 processors.

## 11. Conformance and limits {#conformance}

`CompilerContractTests` covers loans and conversions. `eng/tests/portable-control.mjs` checks traps, return values and arithmetic. `eng/tests/native-abi.ps1` checks sizes, offsets, client hashes and execution before and after an additive upgrade. Compatibility is specific to the library, ABI version, operating system and architecture. Local evidence covers Windows x64 and Linux x64. macOS needs a CI result. Binaries are specific to each target.

Guarantees for other combinations of platforms and versions remain open. See the [roadmap](../overview/evolucion).
