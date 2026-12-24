---
title: Compute four numbers at a time
description: The Double4 type, the functions of vela.core.simd, when they are faster and what happens with a number that is infinite.
---

# Compute four numbers at a time

::: info Since Vela 0.11.0
`vela.core.simd` uses the vector instructions of the processor in images, statistics and simulations. To use several cores, see [`vela.core.parallel`](./parallel). A program can [use both](#speed).
:::

```vela
include vela.core.simd;

fn main() -> Void {
    let prices = simd.of(10.0, 20.0, 30.0, 40.0);
    let total = prices * 1.16 + 5.0;
    print(simd.sum(total));
}
```

Output: `136`.

`Double4` is a value with four `Double`. `+`, `-`, `*` and `/` work on the four at once, and a `Double` or an `Int` next to a `Double4` is used four times.

Try the functions for a whole list first. `simd.sum(values)`, `simd.dot(a, b)`, `simd.smallest(values)` and `simd.largest(values)` need no `Double4` and are from 3 to 6 times faster than a loop.

## Functions {#functions}

`values` is an `Array<Double>` or a `List<Double>`. `a` and `b` are `Double4`, or one of them is a number.

| Function | What it does |
| --- | --- |
| `of(a, b, c, d)`, `repeat(x)` | Creates a `Double4` with four numbers, or with the same one four times |
| `read(values, start)` | Reads four elements that are together |
| `write(values, start, a)` | Changes four elements that are together |
| `get(a, position)` | Returns one of the four numbers. The first position is 0 |
| `sum(a)`, `sum(values)` | Adds the numbers |
| `dot(a, b)`, `dot(values, others)` | Multiplies the numbers in the same position and adds the results |
| `smallest(values)`, `largest(values)` | Returns an optional value, which is empty when the list is |
| `min(a, b)`, `max(a, b)` | Keeps the smaller or the larger number of each position |
| `abs(a)`, `sqrt(a)`, `floor(a)` | Applies the function to each number |
| `less(a, b)`, `less_or_equal(a, b)`, `equal(a, b)` | Compares each position and returns a `Mask4` |
| `select(mask, a, b)` | Takes the number of `a` where the answer is true, and the one of `b` elsewhere |
| `any(mask)`, `all(mask)`, `count(mask)` | Tells whether one answer is true, whether the four are, and how many |
| `sum_bytes(data)`, `dot_bytes(data, other)` | Adds or multiplies `Bytes` |

`Mask4` has four answers. Join them with `&` and `|`, and change them with `!`. An `if` needs one answer, so use `any` or `all` there.

`a == b` tells whether the four numbers are equal. `a < b` is an error, because it could mean several things.

## A complete program {#example}

This program describes an image, changes its contrast and lets four balls fall.

```powershell
vela run examples/simd-report.vela
```

<<< @/../examples/simd-report.vela{vela}

```text
before: from 0 to 255, mean 127.21, variance 5458.6
after:  from 0 to 255, mean 142.82, variance 8823.6
after 3 seconds the balls bounced 12 times and are at Double4(6, 34, 169, 549) centimeters
```

- **The end of a list.** `adjust` works in groups of four and finishes the last elements one by one. `read` and `write` fail with `VelaIndexOutOfRangeException` if one of the four elements does not exist.
- **Choose instead of jump.** The four numbers follow the same path, so `fall` computes both possibilities and `select` takes one for each ball.

## Infinite and undefined numbers {#finite}

A `Double` that overflows raises a failure in the operation. In a `Double4`, the number stays infinite or undefined, and the failure comes when it leaves: in `get`, `sum`, `dot` or `write`.

```text
Invalid arithmetic operation 'sum of a number that is infinite or undefined'. (report.vela:12:11)
```

This lets one number finish before the other three, as in a Mandelbrot image. Three rules keep the failure from being lost:

- Every operation with such a number gives another one. This includes `min`, `max` and a division by infinity, which in other languages can hide it.
- Only `select` can discard it. A comparison with an undefined number is false.
- `write` changes nothing when it fails, so an array never contains one.

## The same result on every computer {#order}

`Double4` always has four numbers, also on a processor whose vectors are smaller or larger. A program gives the same result on all of them.

`simd.sum` and `simd.dot` add in groups, so the last digits can differ from the ones of a normal loop.

## When it is faster {#speed}

Time in microseconds of the [test program](https://github.com/stescobedo92/VelaMiniCompiler/blob/master/benchmarks/simd/simd.vela), on one core of an Intel i9-12900K with Windows 11. The lists have 10,000 numbers. Each number is the least of 21 runs.

| Test | Normal loop | `simd` | `simd` with `--cpu x86-64-v3` |
| --- | ---: | ---: | ---: |
| Mandelbrot of 1000 × 1000 | 46,214 | 14,988 | 11,864 |
| `sum` | 3.86 | 0.67 | 0.69 |
| `dot` | 5.78 | 1.13 | 1.31 |
| `largest` | 3.08 | 1.02 | 0.99 |
| Contrast and square root of each pixel | 11.39 | 6.11 | 6.00 |

- **Add the cores.** The same Mandelbrot takes 2,159 microseconds when `parallel.sum` divides its rows between 8 cores, 21 times less than the normal loop. In a parallel loop, `write` accepts the row of the iteration, such as `rows[y]`. It rejects an array that all the iterations share.
- **The compiler already does the simple loops.** A loop such as `c[i] += x * b[i]` uses the vector instructions without this module. Measure before you change a loop.
- **Use [`--cpu`](./targets) when you know the computer.** Without it, the program runs on any x64 processor and does each operation in two halves.
