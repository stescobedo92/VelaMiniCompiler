---
title: Language tour
description: Types, classes, enums with data, generics, match, async, tests, and modules.
---

# Language tour

Vela uses brace-based syntax with mandatory primary constructors on classes,
checked arithmetic, and exhaustive `match` for enums / `Option` / `Result`.

```vela
record Point {
    x: Int;
    y: Int;
}

fn length_sq(p: Point) -> Int {
    return p.x * p.x + p.y * p.y;
}
```

Highlights:

- Numeric types: `Int`, `UInt`, `Long`, `Float`, `Double`, `Decimal`, with
  `0xFF`, `0b1010`, `1_000_000`, `1e-9`, and `L`/`U`/`f`/`d`/`m` literals
- `Text`, `Bool`, collections (`List`/`Vector`, `HashMap`, …)
- `async fn` + `await` + `Cancellation`
- `include vela.core.<module> as alias;`
- Lambdas such as `fn(x: Int) -> Int { return x * x; }`, typed as `Fn<(Int), Int>`
- Enums with data, constrained generics, and `@test` functions (below)

## Expressions and control flow

```vela
const LIMIT: Int = 60 * 60;

fn main() -> Void {
    var total: Int = 0;
    for i in 0..LIMIT step 5 {
        if i % 2 == 0 && i != 10 || i > 100 {
            total += i;
        }
    }

    let size: Text = if total > 1000 { "large" } else if total > 0 { "small" } else { "empty" };
    let found: Int? = some<Int>(7);
    let next: Int = match found {
        case Some(value) => value + 1,
        case None => 0,
    };

    print($"total={total} size={size} next={next}");
}
```

- `&&`, `||`, and `!` short-circuit; `%` is the truncated remainder.
- Bitwise `&`, `|`, `^`, unary `~`, and shifts `<<`/`>>` work on `Int`, `UInt`,
  and `Long` (non-short-circuit `&`/`|`/`^` also on `Bool`) with C-family
  precedence; shift counts are validated instead of masked.
- `+=`, `-=`, `*=`, `/=`, `%=`, `&=`, `|=`, `^=`, `<<=`, and `>>=` are statements.
- Maps iterate as `(key, value)` tuples, `PriorityQueue` iterates a sorted
  snapshot without draining, and `BitSet` iterates set indexes; all of them
  destructure with `for (key, value) in map { }`.
- `for i in a..b`, `a..=b`, and `step n` compile to allocation-free loops.
- `if … else if … else` works as a statement and as an expression
  (`let x = if c { a } else { b };`); `match` expressions use
  `case pattern => value` arms. A `match` over a `Bool` needs `true` and
  `false`, or a `default`.
- A statement must do something: a value that nobody uses is an error
  (`VEL3053`), and the result of a call can be ignored. In an `async fn`, write
  `await` before the call of another one, or keep its task with `let`.
- `$"…{expression}…"` formats with the invariant culture.
- `const` values are computed at compile time and substituted at each use.

## Copy a record {#copy-a-record}

`with` copies a record and changes the fields that you name. The original keeps its values, so a function can return a new state without repeating every field.

```vela
let home = Point(3, 4);
let moved = home with { x: 10 };   // Point(10, 4)
```

The new values are evaluated in the order in which you write them. For a nested record, use another `with` inside. A name that is not a field reports `VEL3009`, and a class or a struct reports `VEL3002`. The word `with` remains valid as a name in other places.

::: info Since Vela 0.8.0
`with`, and the use of a variant as a function, need Vela 0.8.0 or later. Run `vela run examples/record-updates.vela` to try both.
:::

## Enums with data

Enum variants can carry fields. Build a variant with positional or named
arguments; `match` binds its fields by position and checks that every variant is
handled, in statement and expression form.

```vela
enum Shape {
    Circle(radius: Double),
    Rect(width: Double, height: Double),
    Empty,
}

fn area(shape: Shape) -> Double {
    return match shape {
        case Circle(r) => 3.14159 * r * r,
        case Shape.Rect(w, h) => w * h,
        case Shape.Empty => 0.0,
    };
}

fn main() -> Void {
    let square = Shape.Rect(width: 2.0, height: 2.0);
    print(area(square));
    print(square == Shape.Rect(2.0, 2.0));
}
```

- `_` skips a field (`case Shape.Rect(w, _)`). Patterns may drop the enum name
  (`case Empty`, `case Red`) for plain enums too; a member name wins over a
  constant with the same name.
- An enum with data lowers to a readonly struct with a one-byte tag, and its
  variants share field slots by type. Values never allocate, compare and hash
  by value, and work with `==`/`!=` and as `HashMap` keys.
- An enum cannot contain itself by value (`VEL3036`); recurse through a `List`
  or a class. Variant fields take no default values, and `switch` rejects enums
  with data: use `match`.
- Without its arguments, a variant with data is the function that creates it.
  `Shape.Circle` is a value of type `Fn<(Double), Shape>`, so you can pass it to
  a function that expects one.

## Generics, interfaces, and lambdas

A type parameter can take one constraint: `Comparable` (`<`, `<=`, `>`, `>=`,
`==`), `Equatable` (`==`, `!=`), `Numeric` (`+ - * / %`, unary `-`, and
comparisons), or an interface whose methods can then be called on `T`. `==` and
`!=` work on any type parameter, even an unconstrained one.

```vela
interface Named {
    fn name() -> Text;
}

class Dog(label: Text) implements Named {
    fn name() -> Text {
        return label;
    }
}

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

fn describe<T: Named>(item: T) -> Text {
    return $"I am {item.name()}";
}

fn main() -> Void {
    let reals: List<Double> = [0.5, 0.25];
    print(largest("pear", "apple"));
    print(sum(reals));
    print(describe(Dog("Rex")));

    let named: Named = Dog("Fido");
    let repeat: Fn<(Named, Int), Text> = fn(item: Named, times: Int) -> Text {
        return $"{item.name()} x{times}";
    };
    print(repeat(named, 3));
}
```

- Constraints are checked wherever a generic function is called or a generic
  type is constructed (`VEL3037`).
- Under `Numeric`, numeric literals and values convert to `T` with overflow
  checks (`var total: T = 0;`).
- Classes and structs convert implicitly to the interfaces they implement, and
  interface methods can be called on interface-typed values.
- Lambdas take up to 16 parameters of any type and return any type. A lambda
  that captures nothing is cached instead of allocating on every evaluation.

## Functions as values {#functions-as-values}

A function is a value: a variable, a field, a list or a map can hold it. You can call every expression that has a function type, such as `steps[0](5)` or `make()()`. A method can have its own type parameters, also in a generic class.

```vela
class Box<T>(value: T) {
    fn map<R>(change: Fn<(T), R>) -> Box<R> {
        return Box<R>(change(value));
    }

    fn get() -> T {
        return value;
    }
}

class Button(label: Text, on_click: Fn<(Text), Void>? = nil) {
    fn click() -> Void {
        if on_click.has_value {
            on_click.value(label);
        }
    }
}

fn double(x: Int) -> Int {
    return x * 2;
}

fn main() -> Void {
    let text = Box(4).map(fn(x: Int) -> Text { return $"number {x}"; });
    print(text.get());

    let steps: List<Fn<(Int), Int>> = [];
    steps.append(double);
    steps.append(fn(x: Int) -> Int { return x + 1; });
    print(steps[1](steps[0](5)));

    Button("Cancel").click();
    Button("Save", some<Fn<(Text), Void>>(fn(label: Text) -> Void { print(label); })).click();
}
```

It prints `number 4`, `11` and `Save`.

- `[]` and `nil` take their type from their place: the type of a variable, a field, a parameter or the result. Without one, the compiler reports `VEL3006`.
- `Fn<(Text), Void>?` is an optional function. Test `has_value` before you call `value`.
- A parameter can have `nil`, a lambda or the name of a function as its default value. The default is evaluated in each call that omits the argument, and it can read the parameters before it.
- Write the type arguments when no argument gives them: `box.map<Text>(change)`.
- A type parameter of a method needs a name that its class does not use (`VEL3000`).

## Concurrency

Typed channels, task groups, mutexes, and cooperative cancellation are covered
in the [structured concurrency guide](/guides/concurrency), with a runnable
producer/consumer pipeline in the
[concurrent pipeline example](/examples/concurrent-pipeline).

## Tests

Mark top-level functions with `@test` and run them with
[`vela test`](/reference/cli#tests). A test takes no parameters, returns
`Void` (it may be an `async fn`), and fails when an `assert` fails or a runtime
error escapes.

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

The `assert` message is optional and is evaluated only when the assertion
fails; without one, the failure quotes the condition.

Full grammar notes remain in the repository file `docs/Vela-language.md`
(DocFX/API archive companion).
