# Vela language guide

Vela uses braces for blocks and semicolons for simple statements. The language
is statically checked and lowers to C# plus the Vela runtime before Native AOT
publishing. Whitespace improves readability but does not change program meaning.

## Minimal program

```vela
include vela.core;

fn main() -> Void {
    let message: Text = "Hello, Vela!";
    print(message);
}
```

Every source file that uses core language services starts with
`include vela.core;`. `main` may return `Int` as a process exit code or `Void`
for an implicit successful exit. `Void` is legal only as a return type; the
legacy source spelling `Unit` produces warning `VELW001`.

## Bindings, values, and conversion

`let` creates an immutable binding and `var` creates a mutable binding. Available
numeric types are `Int`, `UInt`, `Long`, `Float`, `Double`, and `Decimal`.
`Text` is the canonical string type; `String` is an alias. `Bool`, `Any`,
`Array<T>`, `Option<T>`, `Result<T, E>`, and generic collection types are also
available. There is no `UFloat` type.

```vela
let title: Text = "Vela";
var count: Int = 1;
count = count + 1;

let total: Long = Long(count);
let decimalTotal: Decimal = Decimal(total);
let ratio: Double = Double(decimalTotal);
```

Integer, decimal, and conversion overflow checks are explicit runtime operations.
Division by zero, non-finite floating results, invalid conversion, and invalid
array access report a Vela runtime exception with the originating source location.

Numeric literals accept hexadecimal (`0xFF`) and binary (`0b1010`) integers,
`_` digit separators between digits, exponents, and type suffixes: `L` (Long),
`U` (UInt), `f` (Float), `d` (Double), and `m` (Decimal). An unsuffixed integer
is an `Int` and an unsuffixed real is a `Double`.

```vela
let mask: Int = 0xFF_FF;
let population: Long = 8_100_000_000L;
let epsilon: Double = 1e-9;
let price: Decimal = 19.99m;
```

`const` declares a compile-time constant, at top level (in any order) or inside a
block. The initializer may use literals, other constants, `Int` arithmetic, text
concatenation, and logical operators; the value is substituted at every use, so a
constant costs nothing at run time.

```vela
const SECONDS_PER_DAY: Long = 60 * 60 * 24;
const GREETING: Text = "Hola" + ", Vela";
```

Arithmetic operators are `+`, `-`, `*`, `/`, and `%` (truncated remainder, as in
C#). Compound assignments `+=`, `-=`, `*=`, `/=`, and `%=` are statements; a
target with side effects, such as `values[next()] += 1`, is evaluated once.
Logical operators `&&`, `||`, and `!` take `Bool` operands and short-circuit;
precedence follows C: `||`, then `&&`, bitwise `|`, `^`, `&`, equality,
relational, shift, additive, multiplicative, and unary operators.

Bitwise operators `&`, `|`, `^`, unary `~`, and shifts `<<`/`>>` (with compound
assignments `&=`, `|=`, `^=`, `<<=`, `>>=`) apply to `Int`, `UInt`, and `Long`;
on `Bool`, `&`/`|`/`^` evaluate both operands like C#. Integer literals widen
to the other operand's type as in arithmetic, and mixing different integer
types otherwise is an error. The shift count must be a non-negative `Int`
smaller than the operand width; unlike C#, an out-of-range count is a
predictable arithmetic error instead of being masked.

```vela
var total: Int = 0;
total += 10 % 3;
var flags: Int = 0b1010;
flags |= 0b0101;
flags &= ~0b0010;
if total > 0 && !(total == 2) || flags << 1 > 20 {
    print("positive");
}
```

Interpolated strings evaluate `{expression}` holes and format them with the
invariant culture; `{{` and `}}` produce literal braces.

```vela
print($"Hola {name}, tienes {age} años");
```

## Functions and control flow

Functions use `fn`, typed parameters, and an optional return type. Statements in
blocks terminate with `;`; declarations and control-flow bodies use `{` and `}`.

```vela
fn factorial(value: Int) -> Int {
    assert value >= 0, "factorial requires a non-negative Int";
    if value == 0 {
        return 1;
    } else {
        return value * factorial(value - 1);
    }
}
```

Required parameters precede optional parameters. Defaults run at the call site,
may reference earlier parameters, and every argument expression is evaluated
exactly once. Positional arguments precede named arguments.

```vela
fn connect(host: Text, port: Int = 8080, timeout_ms: Int = 5000) -> Void { }

connect("localhost");
connect("localhost", timeout_ms: 1000);
connect(timeout_ms: 2500, host: "localhost", port: 9000);
```

`if`/`else if`/`else` and `for` use the same brace model. A `for` loop iterates a
collection or an integer range: `start..end` excludes the end, `start..=end`
includes it, and `step` sets the distance (negative steps count down). Ranges
compile to plain counted loops and allocate nothing.

```vela
for value in values {
    print(value);
}

if score >= 90 {
    print("A");
} else if score >= 80 {
    print("B");
} else {
    print("C");
}

for i in 0..10 { print(i); }
for i in 10..=0 step -2 { print(i); }
```

`if` and `match` also produce values in expression position. An `if` expression
requires an `else` branch, and match arms use `=>`:

```vela
let grade: Text = if score >= 90 { "A" } else if score >= 80 { "B" } else { "C" };
let label: Text = match state {
    case State.Ready => "ready",
    case State.Running => "running",
    default => "other",
};
```

`while`, `break`, `continue`, and `switch` add compact imperative control flow.
`break` and `continue` apply only to the nearest `while` or `for`. Switch cases
are isolated brace blocks; they do not fall through and do not require `break`.

```vela
var index: Int = 0;
while index < 10 {
    index = index + 1;
    if index == 3 {
        continue;
    }
    if index == 8 {
        break;
    }
}

switch index {
    case 8 {
        print("stopped");
    }
    default {
        print("other");
    }
}
```

Switch subjects and constant cases (literals or `const` values) support `Int`,
`UInt`, `Long`, `Bool`, and `Text`. The compiler rejects duplicate case values and multiple `default` blocks.
`enum` values are strongly typed and require an exhaustive switch when no
`default` branch is present:

```vela
enum State { Ready, Running, Failed }

fn exit_code(state: State) -> Int {
    switch state {
        case State.Ready { return 0; }
        case State.Running { return 1; }
        case State.Failed { return 2; }
    }
}
```

`match` adds exhaustive variant patterns for enums, `Option<T>`, and
`Result<T,E>`, plus exact primitive literal cases. Use `some<T>`, `none<T>`,
`ok<T,E>`, and `err<T,E>` to construct algebraic values.

```vela
let result = ok<Int, Text>(42);
match result {
    case Ok(value) { print(value); }
    case Err(error) { print(error); }
}
```

Enum variants can also carry fields, which makes the enum an algebraic data
type. Construct a variant with positional or named arguments
(`Shape.Circle(1.5)`, `Shape.Rect(width: 2.0, height: 3.0)`) and a unit variant
by name (`Shape.Empty`). `match` binds the fields by position, `_` discards one,
and a unit variant is matched by name. Patterns may be qualified (`case Shape.Empty`)
or not (`case Empty`), for plain enums as well; a member name wins over a constant
with the same name. Statement and expression matches must cover every variant.

```vela
enum Shape {
    Circle(radius: Double),
    Rect(width: Double, height: Double),
    Empty,
}

fn describe(shape: Shape) -> Text {
    match shape {
        case Circle(r) { return $"circle of radius {r}"; }
        case Shape.Rect(w, _) { return $"rect {w} wide"; }
        case Shape.Empty { return "empty"; }
    }
}

let square = Shape.Rect(width: 2.0, height: 3.0);
print(describe(square));
print(square == Shape.Rect(2.0, 3.0));
```

An enum with data lowers to a readonly struct with a one-byte tag, and its
variants share field slots by type, so values never allocate. They compare and
hash by value, so `==`, `!=`, and `HashMap` keys work. An enum cannot contain
itself by value (`VEL3036`); recurse through a `List` or a class instead.
Variant fields cannot have default values (`P018`), and `switch` rejects enums
with data: use `match`, which can bind the fields.

## Comments, documentation, cleanup, and exceptions

Vela accepts regular line comments (`//`) and nested block comments
(`/* ... */`). Documentation comments (`///` and `/** ... */`) attach to the
next declaration when separated only by whitespace. They preserve source spans
for future editor tooling and support `@param`, `@returns`, `@throws`,
`@example`, and `@deprecated` tags.

Declaration attributes `@since("version")`, `@deprecated("message")`,
`@experimental`, and `@doc(hidden)` are validated metadata for documentation and
future IDE integrations. Deprecated and experimental uses emit warnings without
runtime reflection. `@test` marks a test function (see [Tests](#tests)).

`defer` evaluates its call target and arguments immediately, then executes the
call in last-in-first-out order when its lexical block exits. It runs for normal
completion, `return`, loop control, and exceptions.

```vela
include vela.core.tcp as tcp;

fn send(payload: Text) -> Int {
    let connection = tcp.connect("127.0.0.1", 7007, 1000);
    defer tcp.close(connection);
    tcp.send_text(connection, payload);
    return 0;
}
```

Use typed handlers for predictable runtime failures. Handlers must be ordered
from specific to general; caught errors expose `message` and
`source_location`. `VelaDatabaseException` also exposes `kind` and `code`. A
failure that no handler receives ends the program with one line on standard
error and exit code 1. See [Handle failures](guides/failures.md).

```vela
include vela.core.io as io;

try {
    let payload = io.read_text("config.json");
    print(payload);
}
catch VelaIoException error {
    print(error.message);
}
finally {
    print("configuration read completed");
}
```

## Async functions and cancellation

`async fn` declares its eventual result type, while callers observe a
`Future<T>`. `await` is legal only within an async function. `Cancellation` is
created explicitly through `vela.concurrent` and passed to asynchronous I/O.
The same module provides mutexes, reader/writer locks, `sleep_async`, and task
groups: spawn synchronous work into a group, observe the group's cancellation
handle inside the work, and await `task_group_join_async` so no spawned work
outlives the group. A failure cancels its siblings and surfaces from the join.
Typed `Channel<T>` values connect producers and consumers; use `try_send` and
`try_receive` for non-blocking handoffs or the `_async` forms with cancellation.

```vela
include vela.core.tcp as tcp;
include vela.concurrent as concurrent;

async fn fetch() -> Text {
    let cancellation = concurrent.create();
    let connection = await tcp.connect_async("127.0.0.1", 8080, 1000, cancellation);
    defer tcp.close(connection);
    await tcp.send_text_async(connection, "GET / HTTP/1.1\r\nHost: localhost\r\n\r\n", cancellation);
    return await tcp.receive_text_async(connection, 4096, cancellation);
}
```

## Classes, structs, interfaces, records, and generics

Vela supports reference classes, value structs, interfaces, records, generic
functions, and generic record/object types. Instance members use `self`.

```vela
interface Printable {
    fn render() -> Text;
}

interface Resettable {
    fn reset() -> Void;
}

class Counter(start: Int) implements Printable, Resettable {
    var value: Int = start;

    fn increment() -> Int {
        self.value = self.value + 1;
        return self.value;
    }

    fn render() -> Text {
        return "Counter";
    }

    fn reset() -> Void {
        self.value = 0;
    }
}
```

Every class declares its constructor list at class level (`class Empty()`) and
every class field is initialized. Constructor parameters remain available to
field initializers and methods. The compiler merges and verifies every listed
interface contract. Struct construction remains field-based. Assigning a struct
copies it: `points[0].x = 4` and `points[0].move(4)` change the element of the
list, and a change that only a copy would receive reports `VEL3031`. Classes and structs
convert implicitly to the interfaces they implement, and interface methods can
be called on interface-typed values.

A generic parameter can declare one constraint: `Comparable` allows `<`, `<=`,
`>`, `>=`, and `==`; `Equatable` allows `==` and `!=`; `Numeric` allows
`+`, `-`, `*`, `/`, `%`, unary `-`, and comparisons; an interface makes its
methods callable on `T`. `==` and `!=` work on every type parameter, even an
unconstrained one. Under `Numeric`, numeric literals and values convert to `T`
with overflow checks. Constraints are checked wherever a generic function is
called or a generic type is constructed (`VEL3037`), and an operator the
constraint does not allow is `VEL3002`.

```vela
fn largest<T: Comparable>(a: T, b: T) -> T {
    if a > b {
        return a;
    }

    return b;
}

fn sum<T: Numeric>(values: List<T>) -> T {
    var total: T = 0;
    for value in values {
        total += value;
    }

    return total;
}

fn show<T: Printable>(item: T) -> Text {
    return item.render();
}

let printable: Printable = Counter(1);
print(printable.render());
print(show(Counter(2)));
print(largest(3, 7));
```

Lambdas are function values typed as `Fn<(parameters), result>`. They take up to
16 parameters of any type and return any type, including `Void`; more
parameters, or a parameter of type `Void`, report `VEL3030`. A lambda that captures nothing is
cached, so evaluating it again allocates nothing.

```vela
let square: Fn<(Int), Int> = fn(x: Int) -> Int { return x * x; };
let label: Fn<(Point, Text), Text> = fn(p: Point, name: Text) -> Text {
    return $"{name}=({p.x}, {p.y})";
};
print(square(4));
print(label(Point(1, 2), "origin"));
```

Tuples contain two through eight fixed elements. Tuple and record destructuring
creates immutable bindings, requires exact arity/fields, and allows `_` as a
discard.

```vela
let (host, port) = ("localhost", 8080);
let ServerConfig { name, timeout_ms } = config;
```

Members are package-internal by default. Prefix a top-level declaration with
`public` when it is part of a package API. `public ffi fn` marks a native shared
library export.

## Nullability, arrays, and boxing

`T?` is Vela's explicit optional value representation. `null` is legal for
an optional target or an `Any` binding. Reading `.value` when no value exists throws a
`VelaNullReferenceException`.

Comparing an optional with `null` or `nil` tests whether it is empty. Equality
between two options, results, or structs compares their values. `Any` retains
object identity equality; unbox it to compare the contained typed values. Whether
two equal texts or records are the same object is not specified: it can depend on
how the program was built.

```vela
let boxed: Any = 42;
let number: Int = unbox<Int>(boxed);
let maybe: Int? = try_unbox<Int>(boxed);

var values = Array<Int>(2);
values[0] = number;
print(values[0]);
```

Assignments to `Any` box value types. `unbox<T>` validates the exact Vela type
and fails with `VelaInvalidCastException`; `try_unbox<T>` returns `T?` instead.
All array access is bounds-checked. Array slots containing references, or structs
with reference fields, must be assigned before they are read or enumerated;
otherwise they raise `VelaNullReferenceException`. Numeric slots retain their
zero defaults, optional slots start as `None`, and `Any` slots can contain `null`;
unboxing `Any` still validates the requested type.

## Packages, source libraries, and native libraries

A package has a deterministic `vela.toml` and an optional local dependency list.

```toml
[package]
name = "vela.app"
version = "0.1.0"
kind = "application"

[dependencies]
vela.math = { path = "../vela-math" }
```

Source imports use the package name and an optional alias:

```vela
include vela.core;
include vela.math as math;

fn main() -> Int {
    print(math.add(40, 2));
    return 0;
}
```

`vela build --lib` emits a platform-native shared library and a
`.velaabi.json` manifest. The cross-package importer supports scalar `Bool`,
`Int`, `UInt`, `Long`, `Float`, `Double`, `Text`, `Decimal`, and `Void`
signatures (ABI v2 status/out-buffer protocol). ABI v3 also passes `Array<T>`
and `Option<T>` of one scalar type as bounds-checked buffer payloads; records,
objects, and other collections are intentionally not passed across the ABI
boundary yet. Manifests use version 3 only when a signature needs it.

Use `kind = "source-library"` for Vela libraries that expose rich Vela types.
The compiler links their `src/lib.vela` source into the consuming application,
preserves source locations, and emits no dependency DLL/SO. APIs are called
through the import alias; a source package named `vela.std.config` exports
`config_get_text` as `config.get_text(...)`.

```toml
[package]
name = "vela.std.config"
version = "0.1.0"
kind = "source-library"
```

## Explicit core modules

Core modules are opt-in imports and are trimmed from programs that do not call
them. Their aliases default to the final module name.

| Import | Representative operations |
| --- | --- |
| `vela.core.json` | `serialize`, `read`, `read_partial`, `deserialize`, `is_valid`, `compact`, `pretty`, `quote`, `try_get_text/int/bool` |
| `vela.core.crypto` | passwords, encryption, digests, signatures, random values |
| `vela.core.secret` | values that never appear in the output, in logs or in JSON |
| `vela.core.tcp` | bounded synchronous connect, send, receive, close |
| `vela.core.text` | search, trim, casing, parsing/formatting, Unicode scalar creation |
| `vela.core.math` | `abs`, `min`, `max`, `clamp`, `sqrt`, `pow` |
| `vela.core.time` | exact moments, time zones and monotonic timing |
| `vela.core.date` | calendar dates, their parts and the current day of a time zone |
| `vela.core.random` | fast integer and double random values |
| `vela.core.io` | text and binary files, atomic writes, deterministic listing, paths, temporary workspaces |
| `vela.core.encoding` | UTF-8 byte count, hexadecimal, Base64, URL and HTML conversion |
| `vela.core.env` | environment variables, process arguments, current directory |
| `vela.core.system` | direct bounded process execution, executable lookup, process metadata |
| `vela.core.console` | lines, passwords and the whole input, stdout/stderr output, redirection and color capability |
| `vela.core.gui` | Cross-platform Avalonia UI: forms, layout panels, tabs, trees, dialogs, clipboard, timers, callbacks, and UI-thread dispatch |
| `vela.concurrent` | cancellation, `sleep_async`, mutex/RwLock operations, and task-group create/spawn/join |
| `vela.core.http` | hosted HTTP/REST, Swagger/OpenAPI, simple and detailed TLS client requests, redirect limits, and streamed bodies |
| `vela.core.parallel` | loops, sums and sorts on several cores, without shared changes |
| `vela.core.simd` | `Double4` and `Mask4`, which compute four numbers at a time, and fast sums of lists and bytes |
| `vela.core.di` | Microsoft DI-style service collection/provider, automatic primary-constructor injection, lifetimes, scopes, keyed and multi-resolution |

```vela
include vela.core.json;
include vela.core.crypto;

fn main() -> Int {
    let payload = json.compact("{ \"id\": 42 }");
    let signature = crypto.hmac_sha256("secret", payload);
    print(signature);
    return 0;
}
```

Network and file failures are reported as source-aware Vela runtime exceptions.
TCP offers bounded synchronous calls plus `connect_async`, `send_text_async`,
and `receive_text_async`; async operations require a `Cancellation` handle.

## Tests

`@test` marks a top-level function as a test. A test takes no parameters or
generic parameters, returns `Void` (it may be an `async fn`), and is not named
`main` (`VEL3038`). It passes when it returns and fails when an `assert` fails or
a runtime error escapes. The `assert` message is optional and is evaluated only
when the assertion fails; without one, the failure quotes the condition.

```vela
fn add(a: Int, b: Int) -> Int {
    return a + b;
}

@test
fn adds_small_numbers() -> Void {
    assert add(2, 2) == 4, "2 + 2 must be 4";
}

@test
fn adds_negative_numbers() -> Void {
    assert add(-2, -3) == -5;
}
```

`vela test` runs the application's tests in declaration order, without running
`main` or top-level script statements, and prints per-test timing, failure
locations, and a summary. `--filter text` selects the tests whose name contains
`text` (ignoring case). The exit code is 0 when every selected test passes and 1
otherwise.

## Diagnostics and build output

`vela check` reports source locations, codes, snippets, and colored syntax in
interactive terminals. `vela build` prints phase-level progress by default.
Use `--quiet` to suppress normal progress, `--color never` for plain output, and
`-vv` to reveal raw .NET Native AOT publishing output.

```powershell
dotnet run --project .\src\Vela.Cli -- check .\examples\factorial.vela
dotnet run --project .\src\Vela.Cli -- build .\examples\factorial.vela --output .\artifacts\factorial
dotnet run --project .\src\Vela.Cli -- run .\examples\packages\vela-cli-app -- --name Ada
```

The compiler selects the host runtime identifier by default. Use `vela targets`
to inspect it or `--target <rid>` for an explicit supported Native AOT target.

Builds are incremental: `vela run` and `vela build` reuse a workspace per program
and output, and skip the .NET SDK entirely when neither the generated code nor the
linked runtime changed. `vela clean` removes that cache. `vela run` streams the
program's output live, forwards standard input, and runs the program in the
current working directory. Ctrl+C cancels a build or a running program and exits
with code 130.

Reading a missing map key raises `VelaKeyNotFoundException`, and an out-of-range
`BitSet` index raises `VelaIndexOutOfRangeException`; both carry the source
location and can be caught like other Vela runtime exceptions.

Unused bindings produce warnings: `VELW005` for a local variable or constant
that is never read and `VELW006` for a `var` that is never reassigned (declare
it with `let`). Parameters and loop, `catch`, and pattern bindings are exempt,
and a name starting with `_` is never reported.

`vela fmt` formats a file or every `.vela` file under a directory: four spaces
per bracket nesting level, normalized spacing within each line, and the author's
line breaks and comments kept. It is idempotent and leaves files with syntax
errors untouched. `vela fmt --check` writes nothing and exits with code 1 when
a file is not formatted, for CI.
