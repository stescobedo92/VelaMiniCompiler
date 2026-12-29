---
title: Use several cores
description: Loops, sums and sorts that run on all the cores of the processor, and the errors that the compiler finds in them.
---

# Use several cores

::: info Since Vela 0.10.0
`vela.core.parallel` divides one calculation between the cores of the processor. To wait for the network, a database or other tasks, use [structured concurrency](./concurrency).
:::

```vela
include vela.core.parallel;

fn main() -> Void {
    let squares = parallel.map(0..1000, fn(i: Int) -> Int { return i * i; });
    print(parallel.sum(squares, fn(value: Int) -> Int { return value; }));
}
```

Output: `332833500`.

The iterations run at the same time and in any order. The call ends when all of them have finished, so the next line sees every result. The compiler rejects a loop whose iterations could disturb each other.

## Functions {#functions}

`items` is a range, an `Array` or a `List`.

| Function | What it does |
| --- | --- |
| `for_each(items, work)` | Calls the function with each item |
| `map(items, work)` | Returns the results in the order of the items: a `List` for a list, and an `Array` for a range or an array |
| `sum(items, work)` | Adds the results, which are numbers. A total that does not fit raises `VelaOverflowException` |
| `reduce(items, start, work, join)` | Joins the results with a function, in the order of the items |
| `sort(items)` | Sorts a `List` or an `Array` of numbers, texts, dates or moments |
| `sort_by(list, key)` | Sorts a list by the value that the function gives for each element |
| `sort_with(list, compare)` | Sorts a list with a function that compares two elements, like `list.sort_with` |
| `cores()` | How many cores the program can use |

The three sorts give the same result as `sort`, `sort_by` and `sort_with` of a list. Equal elements keep their order.

In `reduce`, `join` must give the same result when the parts are grouped in another way, as the largest of two numbers or two texts together do. `start` is a value that changes nothing: 0 for a sum and an empty text for a text.

## A complete program {#example}

This program creates 200,000 sales, adds them, finds the best shops and smooths an image.

```powershell
vela run examples/parallel-report.vela
```

<<< @/../examples/parallel-report.vela{vela}

```text
200000 sales, 1009922866 cents, the largest one is 9999
shop 0: 33335 sales, 168229952 cents
shop 2: 33335 sales, 168335448 cents
shop 3: 33335 sales, 168367961 cents
shop 5: 33335 sales, 168383823 cents
shop 1: 33330 sales, 168252330 cents
shop 4: 33330 sales, 168353352 cents
387684
```

## What an iteration can change {#rules}

An iteration can change its own variables, the objects that it creates, and **its own element** of an array or of a list. Every iteration can read what no iteration changes.

`result[i]` is the own element of the iteration `i`. `result[i + 1]` and `result[y * width + x]`, with `x` in `0..width`, also are, because two iterations never write the same one.

Everything else is an error before the program runs:

```text
error VEL3054: All the iterations share 'total' and run at the same time, so this function cannot change it.
 5 |     parallel.for_each(0..prices.length, fn(i: Int) -> Void { total += prices[i]; });
   |                                                              ^~~~~
  = help: Return a value from each iteration, and join them with 'parallel.sum' or 'parallel.reduce'.
```

| Instead of | Write |
| --- | --- |
| `total += prices[i]` | `let total = parallel.sum(0..n, fn(i: Int) -> Int { return prices[i]; });` |
| `names.append(name_of(i))` | `let names = parallel.map(0..n, name_of);` |
| `result[i] = result[i - 1] + prices[i]` | A normal loop, because each iteration needs the one before |
| `result[i % 10] += prices[i]` | A loop over the ten results, where each one adds its own prices |

The compiler follows the functions that the loop calls, also when they change a parameter. A mutex does not make a change of `total` valid. For that kind of work, use the [tasks of a group](./concurrency#share-data).

The compiler also looks inside the types of the values that the iterations share. A value with more than 1,024 different generic types inside, such as options and tuples, or with more than 64 levels of type arguments, counts as one that can change.

### Two names for one object {#same-object}

A list can contain the same object twice, and only the running program knows it. If the loop changes the objects of a list, the program looks for repeated ones before the first iteration:

```text
The elements 1 and 3 of 'rows' are the same object. Two iterations of the loop change it at the same time.
```

This failure is a `VelaConcurrencyException`, and the loop has not changed anything. The program also compares the list with the other variables that the loop uses.

It compares every object in collections of up to 1,024 elements. In a longer one, it only compares each object with the next one, because looking at all of them could take longer than the loop. It never looks for an object that is inside an element. In these two cases your program must give each iteration its own objects.

## Failures and cancellation {#failures}

- When an iteration fails, the loop raises the failure of the **first** one in the order of the items, as a normal loop does. Some of the later iterations can have run.
- The last argument of `for_each`, `map`, `sum` and `reduce` can be a `Cancellation` of [`vela.concurrent`](./concurrency). After `cancel`, no other part of the loop starts. If one was left, the loop raises `VelaCancellationException`.

## Order and real numbers {#order}

- The results have the order of the items. The lines that the iterations print do not.
- A sum of `Double` or `Float` can differ in the last digits from the one of a normal loop, because the numbers are added in groups. It is always the same in every run and with any number of cores.

## When it is faster {#speed}

Time in milliseconds of the [test program](https://github.com/stescobedo92/VelaMiniCompiler/blob/master/benchmarks/parallel/parallel.vela), in an Intel i9-12900K with Windows 11. It has 8 fast cores, 8 slow ones and 24 threads. Each number is the least of 28 runs.

| Test | Normal loop | 8 fast cores | All the cores |
| --- | ---: | ---: | ---: |
| Mandelbrot of 1000 × 1000 | 31.4 | 4.2 | 2.5 |
| Two matrices of 512 × 512 | 16.6 | 3.8 | 3.2 |
| Spectral norm, 40 loops of 1000 rows | 58.8 | 8.9 | 7.6 |
| `sort` of 2,000,000 `Int` | 11.3 | 2.7 | 2.3 |
| `sort_with` of 500,000 records | 9.9 | 1.6 | 1.3 |

- **Use it for the outer loop.** Starting a loop costs about one microsecond. A loop of eight additions is much slower this way.
- **It does not ask for more cores than it needs.** A loop that takes less than about 10 microseconds stays on one or two threads, and `sort` uses one core for fewer than 32,768 numbers.
- **Memory has a limit.** An iteration that only copies data waits for the memory, not for the processor.
- **Loops can be inside other ones.** They share the same threads, so an HTTP server can use them in a route.
