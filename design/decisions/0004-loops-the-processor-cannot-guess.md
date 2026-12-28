# Decision 0004: Two versions of the loops that the processor cannot guess

Date: 2026-12-28. Status: accepted.

## Context

`quicksort` was 14% slower than Go and `queens` 10% slower. The checks were not
the main cause: `queens` without the bounds checks of .NET was only about 6%
faster. Most of the difference was in branches that the processor guesses wrong,
in two shapes that are common in any program:

- a `while` that only moves an index until an element ends it;
- a chain of `&&` or `||` on several elements, which has a jump for each one.

.NET does not turn a branch inside a loop into an instruction without a jump.
Code without those jumps does more work, so it is slower when the processor
guesses well. The compiler cannot know which case a program has: it depends on
the data.

## Choice

1. **Facts from reads** (`CSharpEmitter.Ranges.cs`). A statement that has read
   `a[i]` proves `0 <= i < int.MaxValue`, so `i += 1` needs no check.
2. **Two versions of a loop** (`CSharpEmitter.LoopVersions.cs`). A loop with one
   or two of the shapes above gets a second version. The normal version is the
   code of today, and the second one is in a function of its own, so the normal
   one keeps its registers.
3. **A forecast** (`VelaForecast`). The second version remembers how its tests
   end in windows of 16 iterations and counts the ones that a processor would
   guess wrong. After 128 iterations it goes on, or the loop goes back to the
   normal version and tries again after 1, 3, 7 and finally 1023 starts.
4. **Scans** (`CSharpEmitter.Scans.cs`, `VelaScan`). In the second version, the
   program compares a group of elements with `Vector128` and skips the ones that
   pass. The normal `while` stays after it, so it decides where to stop and
   reports every failure.
5. **Flat conditions** (`CSharpEmitter.FlatConditions.cs`). In the second
   version, guards test first that all the elements exist and that no index
   overflows. Then the condition reads them and joins the results with `&` or
   `|`. If a guard fails, the normal condition runs.

No rule knows the benchmarks. The forecast only changes which version runs, and
both give the same results and the same failures in the same places.

### Where the forecasts live

Each function has one static field for its loops, and each thread has its own
copy. The function finds it in its first line. A forecast that the threads share
made programs with threads up to several times slower, because they share a line
of memory. Finding it in the loop, or after the arguments are read, made easy
loops 1.3 to 1.4 times slower, because the call takes registers from the code
around it. The field is part of the text of the function because
`VelaSyntaxCache` can reuse that text in another program.

### Data that repeats

The processor also learns a loop that does the same each time, up to a few
thousand iterations. So the forecast compares the start of a loop with the
previous time, and scans need 256 elements in front of the loop. Without these
two rules, sorting the same few numbers again and again was twice as slow.

## What was tried and rejected

| Variant | Result |
| --- | --- |
| Reads without the bounds check of .NET in `queens` | About 6% faster, but a mistake in the compiler would read other memory |
| Only the second version, without a forecast | Up to 2.9 times slower in loops that the processor guesses well |
| Both versions of the condition inside one loop, with a history for each | Easy loops up to 1.5 times slower, because .NET runs out of registers |
| Flat conditions on `List` | 2 times slower on average with spans, and 1.2 times with direct reads, because the list can change its array |
| Flat indexes with `VelaElements.Exact` | The conditional move put 8 ms back into `queens` |
| A table of forecasts chosen by the address of the stack | It could read outside the table |
| Real numbers in the loop | 0.6 times the time with hard data, but up to 1.29 with easy data |

## Consequences

- An array of about ten elements that is walked again and again, with one
  element changed each time, takes about twice the time. The processor learns
  most of it, and the forecast sees it as new data.
- A function that has one of these loops and leaves before it takes up to one
  nanosecond more for each call.
- Scans need SSE2. On ARM64, `VelaScan` returns the same index and the normal
  `while` does all the work.
- The code of a loop with two versions is written three times: the second
  version, the normal code that finishes what it leaves, and the normal version.
  A loop with more than 200 nodes, a `break`, a `return` or another loop keeps
  one version, and a function has 7 at most.
- Generic functions, `async` functions, functions with lambdas and the builds
  for the debugger, the profiler and the coverage keep one version.

## What would reverse it

.NET converting data-dependent branches in loops by itself, or a measurement of
real programs where the bad cases above are common.
