---
title: Measure and improve performance
description: Profile a Vela application, choose list and map capacities, and compare latency, CPU time, memory and garbage collection under the same load.
---

# Measure and improve performance

Suppose a report counts 100,000 visits to 500 shops. A list that keeps every visit needs room for 100,000 elements. A map that counts visits by shop needs room for just 500 keys. If the report only needs the totals, you can skip the list entirely.

Start with one question you can test, such as “Does reserving space for the map reduce the time of the slowest batches without raising peak memory?” Keep the input and the expected result with the test.

## Read an application profile {#profile}

From the [source tree](../examples/#setup), run:

```console
vela --version
vela profile benchmarks/languages/vela -- words
```

`vela profile` accepts a file or an application package. Everything after `--` goes to the program. Here `words` selects the test that counts a million words drawn from at most 5,000 different texts. The program runs that test five times and prints its best time. The profile covers all five calls.

| Field | What it measures |
| --- | --- |
| `Compile` | Time the Vela compiler spent on the input |
| `Build` | Preparation of the runnable program, including the SDK build when needed. Check whether the build was cached |
| `Run` | Wall time from launching the child process until it exits, including startup and waits |
| `CPU` | Processor time used by the child across its threads, when available |
| `Peak RSS` | Maximum resident memory of the child process in bytes, when available |

At normal exit, look on standard error for lines starting with `[profile]`. Each gives a function name, `calls` and `inclusive_ms`, in descending order of total elapsed time. Divide `inclusive_ms` by `calls` for the mean per call. You need individual samples to find a percentile.

If `main` spends 80 ms in `load` and 20 ms elsewhere, the two rows can show 100 and 80 ms for 100 ms of work. Nested calls, recursion and concurrent tasks can count the same interval several times. An asynchronous function also counts time spent waiting. A long `Run` with little `CPU` is a reason to check for waits. With several busy threads, `CPU` can exceed `Run`.

The profiler adds work at function entry and exit. Use it to find where to look, then time the application without it in the [publish mode](./targets) you deploy.

### Relate measurements to compiler decisions {#decisions}

```console
vela profile benchmarks/languages/vela --cpu --memory --gc --flamegraph stacks.txt --profile-generate calls.txt -- words
vela analyze --performance benchmarks/languages/vela --memory-budget 1048576 --profile-use calls.txt
vela build benchmarks/languages/vela --profile-use calls.txt --optimization-report --output out
```

`--memory` adds inclusive bytes allocated on the current thread. Async calls show `n/a` because they may change threads. `--cpu` measures the whole process during each invocation, including other busy threads. `--flamegraph` writes folded synchronous stacks weighted by exclusive stopwatch ticks. A line such as `main;count_visits 120` assigns 120 ticks to `count_visits` under `main`.

`--profile-generate` records call counts. At 1,000 calls, `--profile-use` raises the size limit for an inlining hint on eligible functions that only return an expression or a `match`. The runtime still decides whether to inline. Collect a fresh profile after changing names or workloads. The input limit for call profiles and compiler benchmark files is 4 MiB.

A loop also expands the calls to short functions and methods of several statements, such as one that adds to two fields. The function can have declarations, assignments, `if`, `return` and calls, up to 60 syntax nodes, which are 11 statements such as `self.total += value;`. It must have no `await`, lambda, `match`, list or text with values, and call at most one other function. A function without loops that a loop runs also expands its calls to functions of up to 30 nodes. In the programs measured, a loop that mostly calls one of these methods takes between 5% and 50% less time, and a loop with longer work changes little.

These calls are not expanded:

- In a function that can call itself, to keep its stack frame small.
- When the function that has the loop would grow past 1,500 nodes. The deepest loops and the shortest functions go first.
- When the function chooses between two values, as `if odd { x = x ^ mask; }` does, or `match`, `value_or`, and `math.min`, `math.max` and `math.clamp` with whole numbers, also in a function that it calls. It is not a choice when a side writes a field, or reads or writes an element, as `text.code_at` does. The native compiler writes the choice without a jump, but not inside a loop, where a jump that is hard to guess takes longer than the call.
- When the function that has the loop has a deeper loop that calls no function of this kind, or one as deep that also reads elements or uses a `BitSet`, `SmallList`, `SortedMap`, `SortedSet`, `PriorityQueue` or `TextBuilder`, or one as deep that comes later and uses another collection, such as a `List`. The native compiler would do that loop worse, for example with checks that it removes otherwise.
- When a loop of the same function, as deep or deeper, uses a `Queue`, `Stack`, `Deque` or `RingBuffer`. Each operation would become a call.
- With `--optimize size`.

Move the other loop to its own function to expand the calls. A loop that fills a `List` before the one with the calls can take longer, because fewer of its variables stay in registers. In the worst case measured, a function that also creates the object with the methods took 20% more time in all. Filling the list in its own function avoids it.

`--optimization-report` lists applied changes with source locations. Add `--explain` to see skipped opportunities, or run `analyze --performance` for both without publishing. `--memory-budget` warns about individual numeric or boolean list and array allocations whose size the compiler can establish. It uses element size times slots before packing and excludes object headers. It neither limits the process nor adds up all allocations.

## Choose a capacity {#capacity}

| Collection | What to estimate | Example |
| --- | --- | --- |
| `List<Int>` | Elements present at the same time, including repeats | `List<Int>(100000)` for one entry per visit |
| `HashMap<Int, Int>` | Distinct keys present at the same time | `HashMap<Int, Int>(500)` for one counter per shop |
| `Array<Int>` | Fixed length when you need indexed slots from the start | `Array<Int>(500)` for shop IDs from 0 through 499 |

The list and map start with `count == 0`. A capacity is a nonnegative `Int`. It leaves room to grow and sets no upper bound. Use `append` before reading or writing a new list element by index. A second write to the same map key replaces its value and leaves `count` unchanged.

If the estimate becomes available later, call `visits.reserve(100000)` or `counts.reserve(500)` once before the batch. The argument is the **minimum total capacity**: with 80 elements and 20 more coming, request 100. `reserve` preserves the contents and never shrinks the collection. A list exposes `capacity`; use `count` to see how many keys a `HashMap` holds.

Growing a list can copy its elements. Calling `reserve` for one more element on each iteration can repeat that copy. For a filter that keeps few rows, try the usual output size or let the list grow. Put a bound on estimates from requests or files: a large reservation costs memory even when few elements arrive.

### When the compiler reserves space {#automatic-capacity}

With optimizations enabled, the compiler can reserve space when a new empty collection is followed by a range loop with 16 to 2,097,152 known iterations and no explicit step. It looks for a single unconditional `list.append(value)`, `map[i] = value` or `set.add(i)` per iteration, where `i` is the loop index. A filter, an early exit or a read of the collection inside the loop prevents this optimization. A list keeps the capacity that normal growth would have reached.

For a `HashMap<Int, Int>`, a loop that updates a key from its previous value and then assigns `map[key] = i` can also use the iteration count as an upper bound. Repeated keys may leave unused space. If you expect many repetitions, pass your own estimate to the constructor. Check `--optimization-report` for `Reserved` and `--explain` for `Capacity unknown`.

## Keep the smaller or the greater number in a loop {#choices}

Shortest paths, tables of best prices and the least number of each column have the same loop: it computes a number and keeps it if it is better than the one that was there. The compiler computes several elements of such a loop at a time:

```vela
fn lower(best: Array<Int>, before: Array<Int>, cost: Int) -> Void {
    for i in 0..best.length {
        let candidate = before[i] + cost;
        if candidate < best[i] {
            best[i] = candidate;
        }
    }
}
```

You write it as always, with `if` and `else` or with `math.min` and `math.max`. An overflow or a wrong index gives the same message, in the same iteration, and leaves the same elements in the array.

| Part | What the loop needs |
| --- | --- |
| Header | A `for` over a range, or a `while` whose last statement adds or subtracts 1. The index goes one by one, up or down, for at least 12 iterations. A body that uses many collections or does little with them needs more: one that writes in six arrays needs about 200 |
| Elements | `Array` or `List` of `Int`, `Long`, `Float` or `Double`, and the same type in the whole body |
| Indexes | They move one element in each iteration, such as `i`, `i - length` or `row * width + i` |
| Body | `let`, `var`, `if`, `else` and assignments to elements. For real numbers also `*` and `/`, and for `Double` also `math.sqrt` |

Some loops run as before, one element at a time:

- An iteration needs the result of one of the few before it, as in `row[i] = math.min(row[i], row[i - 1])`. More than 16 iterations before is always far enough, and 8 or 16 usually are. When the distance is a variable, or the two arrays can be the same one, the program looks at it when it runs.
- The body calls another function, prints or has a `break`, or the condition of the `while` is more than one comparison.
- An `if` protects more work than what the loop does outside it. All the elements would pay for work that perhaps few of them need, such as `if active[i] > 0.0 { speed[i] = math.sqrt(energy[i]); }`.
- The body only copies elements, without a comparison or an operation.
- The loop comes after an array that has another optimization in the same function: an `Array<Bool>` with [one bit per element](#bool-arrays), or an `Array<Int>` with those conditions whose length is a number of 16,384 or less, such as `Array<Int>(256)`.

A loop that writes in several arrays under a condition usually takes between 30% and 60% of the time that it took when nobody can guess the condition. When the condition repeats every few iterations, the processor guesses it, and the loop can take up to 1.8 times as long. With `--cpu x86-64-v3`, a loop over `Int` or `Double` hardly loses, because one instruction writes the chosen elements.

A loop that compares `Long` numbers needs [`--cpu x86-64-v3`](./targets#native-options), because without it the processor compares only two at a time. Look for `Chose the values` in the output of `--optimization-report`, which also says when a loop needs that option.

## Mark positions in a Bool array {#bool-arrays}

An `Array<Bool>` kept in a `let` that you only use by index or through `length` can take one bit per element instead of one byte. The function must create it outside its loops, and must not return it, pass it to another function or contain a lambda. A constant length must be at least 1,024.

In that array, the compiler replaces the loops that only write one value at regular distances, such as these three:

```vela
for j in (i * i)..=n step i { composite[j] = true; }
for y in 0..height { cells[y * width + x] = alive; }
while j <= n { composite[j] = true; j += i; }
```

The loop can also go down, with a negative step, an index such as `n - 1 - i` or `j -= i`. The program tests the limits only once, and changes many elements at a time when the distance is less than 64 and the loop is long. Loops with 16 iterations or fewer run as before. So do loops that would leave the array, which fail in the same iteration. The value can be `true`, `false` or a variable. Another statement in the body, a computed value or an index such as `j * j` prevents this optimization. Check `--optimization-report` for `Packed` and `Filled`.

## Multiply for a square {#squares}

`x * x` is one multiplication. `math.pow(x, 2.0)` calls a function that accepts any exponent and takes about 25 times longer. The compiler does not replace one with the other, because the last digit can change: it was different for 7 of every 10,000 numbers on Linux and for 4 on Windows. `x * x` is always the `Double` closest to the exact square. When the square is too large for a `Double`, both fail. The same advice applies to `x * x * x`, which rounds twice, if your program accepts a different last digit.

## Time one batch at a time {#example}

Save this as `visits.vela`. It measures the creation and filling of both collections. The [monotonic clock](./date-and-time#elapsed) stops before the checks. The program prints the samples in microseconds after the last batch, then sorts them for the summary.

```vela
include vela.core.time as time;

fn count_visits() -> HashMap<Int, Int> {
    let visits = List<Int>(100000);
    for i in 0..100000 {
        visits.append(i % 500);
    }

    let counts = HashMap<Int, Int>();
    counts.reserve(500);
    for shop in visits {
        counts[shop] = counts.get_or(shop, 0) + 1;
    }
    return counts;
}

fn main() -> Void {
    let samples = List<Long>(100);
    for i in 0..105 {
        let start = time.monotonic_ticks();
        let counts = count_visits();
        let elapsed = time.elapsed_microseconds(start, time.monotonic_ticks());
        assert counts.count == 500;
        for shop in 0..500 {
            assert counts[shop] == 200;
        }
        if i >= 5 {
            samples.append(elapsed);
        }
    }

    for sample in samples {
        print(sample);
    }
    samples.sort();
    let median = (Double(samples[49]) + Double(samples[50])) / 2.0;
    print($"median_us={median} p95_us={samples[94]} max_us={samples[99]}");
}
```

```console
vela profile visits.vela
vela build visits.vela --mode framework-dependent --output out
```

Run `out\visits.exe` on Windows or `./out/visits` on Linux and macOS. Each shop must have 200 visits. The first five batches warm up the program. The profile includes them in the 105 calls to `count_visits`; the summary uses the remaining 100.

For **A**, remove only `counts.reserve(500);`. For **B**, keep it. Build each into a separate directory. To test the list next, keep the map the same and compare `List<Int>()` with `List<Int>(100000)`. Also try a small batch and a different proportion of repeated keys, adjusting the checks to match.

## Avoid unnecessary copies {#copies}

- If visits arrive one at a time and only the totals matter, update `counts` as you read each visit. `get_or(shop, 0)` supplies the initial zero. `counts[shop] += 1` requires the key to exist.
- Walk a map with `for (shop, visits) in counts` when you need both fields. [`keys()` and `values()`](../language/collections#maps-and-sets) each build a list. Keep a copy when you need a snapshot or want to sort the keys. `HashMap` has no guaranteed iteration order.
- [`copy()` and `slice(start, count)`](../language/collections#list) copy elements. For a read-only pass, walk the original list or the required indexes. `filter` and `map` also return lists. For a single total, try one loop that filters and adds.
- `clear()` empties a list and keeps its capacity. Reuse it between batches only when nobody still needs its previous contents. A single large batch can leave a large buffer in use for the life of that list.

## Keep a table in one array {#tables}

A table with `width` columns fits in one `Array`, with each cell at `row * width + column`:

```vela
fn blur(table: Array<Int>, result: Array<Int>, rows: Int, width: Int) -> Void {
    for row in 1..rows - 1 {
        for column in 1..width - 1 {
            let cell = row * width + column;
            let around = table[cell - width] + table[cell - 1] + table[cell + 1] + table[cell + width];
            result[cell] = (table[cell] * 4 + around) / 8;
        }
    }
}
```

Every index is checked. In a loop like the inner one, where each iteration changes the indexes by the same amount, the program checks the first and the last one before it starts and then uses the cells directly. If one of them does not exist, it checks each cell as always, and fails in the same one with the same message.

- It works in a loop that has no other loop inside: a `for` over a range of `Int`, or a `while` whose condition limits a variable that only grows or only shrinks, as in `while j >= 0 && values[j] > x`. The amount has to be a number in the source, such as `j -= 1`.
- The array has numbers or `Bool`, or it is a table made of rows like those: [see below](#rows). It is a variable or a parameter, and the loop does not assign another array to it. If it is a field, give it a name before the loop: `let cells = grid.cells;`. Do the same with a field, or the `count` of a list, that the index or the condition of a `while` uses: `let width = grid.width;`. A `List` checks each index.
- The index is made with `+`, `-` and `*`, and only the variable of the loop changes in it. In `values[order[i]]`, only `order[i]` is checked before the loop.
- A condition limits the cells that it protects: `if column > 0 { total += table[cell - 1]; }` does not need the cell before the first one.
- Walk the cells of a row in the inner loop. They are together in memory, and the ones of a column are not.
- Put the loop in a function that receives the table. An `async fn` checks each index. An `Array<Bool>` with [one bit per element](#bool-arrays), or an `Array<Int>` with those conditions whose length is a number of 16,384 or less, such as `Array<Int>(256)`, has another optimization instead of this one.

The check before the loop takes as long as a few iterations, so a loop that has fewer checks each cell. So does one with so much other work for each cell that nobody would notice the difference.

Nobody knows how many iterations a `while` has, or a `for` with `break` or `return`. They check each cell in the first two, and then the first and the last index of the rest, if all of this is true:

- The body is short, and does not have `break` and `continue` at the same time. The arithmetic of the indexes also counts, so a body with two conditions over several cells of a table can be too long. A name for an index that repeats makes it shorter.
- An index has arithmetic, such as `table[row * width + column]`, or the loop uses two or more different cells, with indexes like the ones above, and does not change all of them, or it uses [a row of a table](#rows). A `while` that only looks for `a[i]` or adds it to a total checks every index, and so does one that swaps `a[i]` and `a[j]`.
- A `while` is in a function without function values and without `try`.

In a `for`, the gain starts with rows of two or three cells. A `while`, or a `for` with `break` or `return`, needs longer ones: with fewer than four cells it checks all of them. The gain grows with the length. A loop that almost always has no iterations, or only one, takes longer, because it also has to find out that it is short. One that compares two rows, and finds a difference in the first cells, can take up to twice as long. One that counts the cells that meet a condition, three cells of a row at a time, such as the neighbours of a cell, took 35% longer on one of our computers and 5% longer on the other.

`vela build --optimization-report` shows these loops with the text `Checked the indexes once`. One that also keeps an element for the next iteration, such as `a[i - 1]`, can show `Reused elements across iterations` instead.

### A table made of rows {#rows}

An `Array<Array<Int>>` keeps each row in its own array, so `table[row][column]` finds the row first and the cell after it. When the row is the same in all the iterations, the inner loop finds it once:

```vela
fn areas(cells: Array<Array<Int>>, sums: Array<Array<Int>>, count: Int) -> Void {
    for row in 1..count {
        for column in 1..count {
            sums[row][column] = cells[row][column] + sums[row - 1][column] + sums[row][column - 1] - sums[row - 1][column - 1];
        }
    }
}
```

- The rows have numbers or `Bool`. A table can also have tables as rows, as in `cube[z][y][x]`. With a `List` of rows, most loops find the row in each iteration.
- The loop does not put another row in any table, and only calls functions that are one arithmetic expression, such as `math.max`. If it calls a method, `print`, a function with an `if` or a function that a variable keeps, or if it has a `switch` or a `$"..."`, it finds the row in each iteration.
- A row that does not exist only fails when the program uses it, in the same iteration and with the same message as always. A loop with an `if` that skips a row that does not exist, such as the one before the first, takes longer than it would without this: up to 1.7 times as long with rows of 3 cells, and 1.2 times with 40. Give those rows a loop without that part.
- In a loop over a column, as in `table[row][0]` for each `row`, the program checks the first and the last row before the loop, and the cell of each one in its iteration.
- A loop that keeps the smaller or the greater number, such as the one of the shortest paths between all the pairs of a graph, [computes several elements at a time](#choices) first. It finds the rows once for the iterations that are left.

One array with `row * width + column` still takes less memory, and its rows are together.

## Compare two builds {#compare}

1. Record the two revisions, commands, Vela and SDK versions, publish mode, OS, CPU, available cores, memory limit and cache state. Use the same input, seed, background load and concurrency. Check outputs, failures and exit codes first.
2. Decide what one sample represents. For startup, launch a fresh process for each sample. For steady operation, warm up each process the same way. Keep startup and steady operation in separate series. If a short operation takes zero microseconds, time a batch and report its size.
3. Alternate the order across runs, for example A, B, B, A. Repeat with fresh processes. Save the raw samples in order, their units, the number discarded for warm-up and the number measured. Keep slow samples and record failures separately.
4. Sort a copy of each series. The **median** is the middle value, or the mean of the two middle values. For **p95**, use position `ceil(0.95 × n)` counting from 1. With 100 samples that is position 95, index 94. Also report the maximum. With fewer than 20 samples this p95 is the maximum.
5. Report A and B side by side. For elapsed time, `100 × (B − A) / A` gives the percentage change when A is positive. Compare the change with the variation between repeated runs of A. If the difference disappears when you reverse the order, repeat before drawing a conclusion.

### Memory and garbage collection {#memory}

Record peak RSS for each fresh process. A process peak includes startup, warm-up and the runtime itself. Report the median and largest of those peaks. A peak cannot tell you how many bytes the program allocated over time or how many objects remain live.

`vela profile visits.vela --gc` prints one `[gc]` line at normal exit. `allocated_bytes`, `gen0`, `gen1`, `gen2` and `pause_ms` cover the application process, including startup and profiling. Heap size, fragmentation and committed bytes describe the last collection and may be zero before the first one. Use a runtime trace to locate individual pauses.

Compare pause timestamps with slow batches. A lower allocation rate can coexist with a higher peak if the program keeps larger buffers. Check both under the memory limit and concurrency you expect in production.

## Test HTTP and SQL under load {#http}

Measure latency at the client for each route and method. Fix the request body, response size, authentication, connection reuse, concurrency, warm-up and duration. Give the load generator separate cores or another machine and check that it can sustain the load. Repeat at several concurrency levels, keeping each level separate.

Record successful requests per second, status codes, timeouts, median, p95 and p99 latency, and the server's CPU time, memory peak and GC data. Compare response bodies too. A fast error response can raise the request rate. To combine runs, use individual request times or compatible histograms; averaging several p95 values does not give the p95 of all requests.

For a route that uses [SQL](./data), time connection setup, the query and row reading, and JSON serialization separately. Keep the database contents, indexes, transaction boundaries and [connection pooling](./data#pooling) the same. Count queries and rows per request. If a lookup should return at most one row, `db.query_one<T>` returns an empty option for zero rows and fails on a second row. `db.query_many<T>` builds the full list. Keep parameters bound in both versions.

## What the repository benchmarks measure {#benchmarks}

These commands use the Vela 0.14.0 source tree, Node.js and an installed `vela`. The second also needs `bombardier` on the path and a free local port 18090. The example masks assign logical processors 0–1 to the server and 2–7 to the client. Adjust them to your machine. Outside Windows the scripts use `taskset` when you specify masks.

```console
node benchmarks/languages/run.mjs --only vela --tests map,words,graph --rounds 7 --memory yes --json loops.json
node benchmarks/languages/http.mjs --only vela --connections 64 --seconds 5 --server-cores 3 --client-cores fc --json http.json
```

- **Loop tests.** Each process reports its best of five timings. The JSON preserves these samples in round order, their minimum, median and p95. `--baseline before/main` alternates two builds and checks their answers. A positive `timeSavedPercent` means less time, using the geometric mean of the ratios of median times across tests. `--memory yes` adds one separate peak measurement per program and test, in decimal MB in the table and bytes in JSON.
- **HTTP.** `http.mjs` checks a response and warms up for two seconds per route. Each interval records successful requests, mean requests per second, and median, p95 and p99 latency in milliseconds. Errors or responses outside 2xx invalidate the run. The routes serve text, a JSON list, a path parameter and a JSON round trip. They exercise no database.
- **Compiler.** [`vela bench`](../overview/development#metrics) reads sources once, warms up and alternates 20 full compilations with 20 cached ones. It compares generated code and reports median, p95 and mean bytes allocated per pass on the compiler thread. Disk reads and SDK builds are outside the timed passes. The application never runs.

Save compiler results with `vela bench visits.vela --output before.json`. Repeat with `vela bench visits.vela --compare before.json --regression 10 --output after.json` to fail if median time or bytes per pass increase by more than 10% in either mode.

Use the [published results](../overview/performance#repeat) to reproduce a specific comparison. For a decision about your application, keep the before and after measurements for its own workload.
